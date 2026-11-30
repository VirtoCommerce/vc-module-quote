using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
using Moq;
using VirtoCommerce.CartModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.DistributedLock;
using VirtoCommerce.QuoteModule.Core;
using VirtoCommerce.QuoteModule.Core.Models;
using VirtoCommerce.QuoteModule.Core.Services;
using VirtoCommerce.QuoteModule.ExperienceApi.Commands;
using Xunit;

namespace VirtoCommerce.QuoteModule.Tests.Handlers;

/// <summary>
/// One proposal must produce at most one order, and a failed approval must not leave
/// the shared cached quote in a state the database does not have.
/// </summary>
public class ApproveQuoteCommandHandlerTests
{
    private const string QuoteId = "quote-1";

    [Fact]
    public async Task Handle_ProposalSent_OneOrderAndQuoteSavedAsOrdered()
    {
        // Arrange
        var store = new QuoteStore(QuoteStatus.ProposalSent);
        var orderBuilder = new CountingOrderBuilder();
        var handler = GetHandler(store, orderBuilder, new RecordingLockService());

        // Act
        var result = await handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert
        result.OrderId.Should().NotBeNullOrEmpty();
        orderBuilder.Count.Should().Be(1);
        store.SavedStatus.Should().Be(QuoteStatus.Ordered);
    }

    [Fact]
    public async Task Handle_NotProposalSent_ValidationErrorAndNoOrder()
    {
        // Arrange
        var store = new QuoteStore(QuoteStatus.Processing);
        var orderBuilder = new CountingOrderBuilder();
        var handler = GetHandler(store, orderBuilder, new RecordingLockService());

        // Act
        var act = () => handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<ExecutionError>();
        orderBuilder.Count.Should().Be(0);
        store.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_DoesNotMutateTheInstanceTheServiceReturned()
    {
        // Arrange: QuoteRequestService returns its cached instance; changing it changes what every other caller sees
        var store = new QuoteStore(QuoteStatus.ProposalSent);
        var handler = GetHandler(store, new CountingOrderBuilder(), new RecordingLockService());

        // Act
        await handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert
        store.ReturnedInstances.Should().NotBeEmpty();
        store.ReturnedInstances.Should().OnlyContain(x => x.Status == QuoteStatus.ProposalSent);
    }

    [Fact]
    public async Task Handle_OrderPlacementFails_QuoteStaysOrderedAndRetryPlacesNoOrder()
    {
        // Arrange
        var store = new QuoteStore(QuoteStatus.ProposalSent);
        var orderBuilder = new CountingOrderBuilder { Fail = true };
        var handler = GetHandler(store, orderBuilder, new RecordingLockService());

        // Act
        var act = () => handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert: placement may have stored the order before throwing, so the quote is not reopened
        await act.Should().ThrowAsync<InvalidOperationException>();
        store.StoredStatus.Should().Be(QuoteStatus.Ordered);
        store.ReturnedInstances.Should().OnlyContain(x => x.Status == QuoteStatus.ProposalSent);

        var retry = () => handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);
        await retry.Should().ThrowAsync<ExecutionError>();
        orderBuilder.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task Handle_ProposalSent_QuoteIsOrderedBeforeTheOrderIsPlaced()
    {
        // Arrange
        var store = new QuoteStore(QuoteStatus.ProposalSent);
        string statusWhenPlacing = null;
        var orderBuilder = new CountingOrderBuilder { OnPlace = () => statusWhenPlacing = store.StoredStatus };
        var handler = GetHandler(store, orderBuilder, new RecordingLockService());

        // Act
        await handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert
        statusWhenPlacing.Should().Be(QuoteStatus.Ordered);
    }

    [Fact]
    public async Task Handle_SaveFails_NoOrderPlaced()
    {
        // Arrange: a failed save must not leave an order that a retry would duplicate
        var store = new QuoteStore(QuoteStatus.ProposalSent) { FailOnSave = true };
        var orderBuilder = new CountingOrderBuilder();
        var handler = GetHandler(store, orderBuilder, new RecordingLockService());

        // Act
        var act = () => handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
        orderBuilder.Count.Should().Be(0);
        store.StoredStatus.Should().Be(QuoteStatus.ProposalSent);
    }

    [Fact]
    public async Task Handle_TakesALockForTheQuote()
    {
        // Arrange
        var store = new QuoteStore(QuoteStatus.ProposalSent);
        var distributedLock = new RecordingLockService();
        var handler = GetHandler(store, new CountingOrderBuilder(), distributedLock);

        // Act
        await handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);

        // Assert
        distributedLock.Resources.Should().ContainSingle().Which.Should().Contain(QuoteId);
    }

    [Fact]
    public async Task Handle_ParallelApprovalsWithoutDistributedLockService_OneOrder()
    {
        // Arrange: the constructor without IDistributedLockService still serializes approvals in-process
        var store = new QuoteStore(QuoteStatus.ProposalSent) { ReturnCopies = true };
        var orderBuilder = new CountingOrderBuilder { Delay = TimeSpan.FromMilliseconds(100) };
        var handler = GetHandler(store, orderBuilder, distributedLockService: null);

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
        {
            try
            {
                return await handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);
            }
            catch (ExecutionError)
            {
                return null;
            }
        })));

        // Assert
        orderBuilder.Count.Should().Be(1);
        results.Count(x => x != null).Should().Be(1);
    }

    [Fact]
    public async Task Handle_ParallelApprovals_OneOrder()
    {
        // Arrange: every call reads its own copy (as on separate platform instances), order placement is slow
        var store = new QuoteStore(QuoteStatus.ProposalSent) { ReturnCopies = true };
        var orderBuilder = new CountingOrderBuilder { Delay = TimeSpan.FromMilliseconds(100) };
        var handler = GetHandler(store, orderBuilder, new RecordingLockService());

        // Act
        var calls = Enumerable.Range(0, 5)
            .Select(_ => Task.Run(async () =>
            {
                try
                {
                    return await handler.Handle(new ApproveQuoteCommand { QuoteId = QuoteId }, CancellationToken.None);
                }
                catch (ExecutionError)
                {
                    return null;
                }
            }))
            .ToArray();
        var results = await Task.WhenAll(calls);

        // Assert
        orderBuilder.Count.Should().Be(1);
        results.Count(x => x != null).Should().Be(1);
    }

    private static ApproveQuoteCommandHandler GetHandler(QuoteStore store, CountingOrderBuilder orderBuilder, IDistributedLockService distributedLockService)
    {
        var converter = new Mock<IQuoteConverter>();
        converter
            .Setup(x => x.ConvertToCartWithTax(It.IsAny<QuoteRequest>()))
            .ReturnsAsync((QuoteRequest q) => new ShoppingCart { Id = "cart-" + q.Id, CustomerId = q.CustomerId });

        return distributedLockService == null
            ? new ApproveQuoteCommandHandler(orderBuilder, converter.Object, store)
            : new ApproveQuoteCommandHandler(orderBuilder, converter.Object, store, distributedLockService);
    }

    private sealed class QuoteStore : IQuoteRequestService
    {
        private readonly object _sync = new();
        private QuoteRequest _stored;

        public QuoteStore(string status)
        {
            _stored = new QuoteRequest { Id = QuoteId, CustomerId = "owner", Status = status, Items = [] };
        }

        public bool ReturnCopies { get; init; }

        public List<QuoteRequest> ReturnedInstances { get; } = [];

        public string SavedStatus { get; private set; }

        public int SaveCount { get; private set; }

        public bool FailOnSave { get; init; }

        public string StoredStatus
        {
            get
            {
                lock (_sync)
                {
                    return _stored.Status;
                }
            }
        }

        public Task<IEnumerable<QuoteRequest>> GetByIdsAsync(params string[] ids)
        {
            lock (_sync)
            {
                var instance = ReturnCopies ? (QuoteRequest)_stored.Clone() : _stored;
                ReturnedInstances.Add(instance);
                return Task.FromResult<IEnumerable<QuoteRequest>>([instance]);
            }
        }

        public Task SaveChangesAsync(QuoteRequest[] quoteRequests)
        {
            if (FailOnSave)
            {
                throw new InvalidOperationException("save failed");
            }

            lock (_sync)
            {
                SaveCount++;
                SavedStatus = quoteRequests.Single().Status;
                _stored = (QuoteRequest)quoteRequests.Single().Clone();
            }

            return Task.CompletedTask;
        }

        public Task<QuoteRequestSearchResult> SearchAsync(QuoteRequestSearchCriteria criteria) => throw new NotSupportedException();

        public Task DeleteAsync(string[] ids) => throw new NotSupportedException();

    }

    private sealed class CountingOrderBuilder : ICustomerOrderBuilder
    {
        private int _count;

        public int Count => _count;

        public bool Fail { get; init; }

        public TimeSpan Delay { get; init; }

        public Action OnPlace { get; init; }

        private int _attempts;

        public int Attempts => _attempts;

        public async Task<CustomerOrder> PlaceCustomerOrderFromCartAsync(ShoppingCart cart)
        {
            Interlocked.Increment(ref _attempts);
            OnPlace?.Invoke();

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay);
            }

            if (Fail)
            {
                throw new InvalidOperationException("order placement failed");
            }

            Interlocked.Increment(ref _count);
            return new CustomerOrder { Id = Guid.NewGuid().ToString() };
        }
    }

    /// <summary>
    /// Records the keys and runs the resolver without locking, like the platform's NoLockService (no Redis):
    /// the handler's own in-process lock must still give one order.
    /// </summary>
    private sealed class RecordingLockService : IDistributedLockService
    {
        public ConcurrentBag<string> Resources { get; } = [];

        public T Execute<T>(string resourceKey, Func<T> resolver, TimeSpan? lockTimeout = null, TimeSpan? tryLockTimeout = null, TimeSpan? retryInterval = null, CancellationToken? cancellationToken = null)
        {
            Resources.Add(resourceKey);
            return resolver();
        }

        public Task<T> ExecuteAsync<T>(string resourceKey, Func<Task<T>> resolver, TimeSpan? lockTimeout = null, TimeSpan? tryLockTimeout = null, TimeSpan? retryInterval = null, CancellationToken? cancellationToken = null)
        {
            Resources.Add(resourceKey);
            return resolver();
        }
    }
}