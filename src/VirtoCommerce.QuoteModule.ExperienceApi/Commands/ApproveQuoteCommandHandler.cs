using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GraphQL;
using MediatR;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.DistributedLock;
using VirtoCommerce.QuoteModule.Core;
using VirtoCommerce.QuoteModule.Core.Services;
using VirtoCommerce.QuoteModule.ExperienceApi.Models;

namespace VirtoCommerce.QuoteModule.ExperienceApi.Commands;

public class ApproveQuoteCommandHandler : IRequestHandler<ApproveQuoteCommand, ApproveQuoteResult>
{
    private static readonly TimeSpan _lockWaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _lockRetryInterval = TimeSpan.FromMilliseconds(200);

    private readonly ICustomerOrderBuilder _customerOrderBuilder;
    private readonly IQuoteConverter _quoteConverter;
    private readonly IQuoteRequestService _quoteRequestService;
    private readonly IDistributedLockService _distributedLockService;

    public ApproveQuoteCommandHandler(ICustomerOrderBuilder customerOrderBuilder,
        IQuoteConverter quoteConverter,
        IQuoteRequestService quoteRequestService)
        : this(customerOrderBuilder, quoteConverter, quoteRequestService, distributedLockService: null)
    {
    }

    public ApproveQuoteCommandHandler(ICustomerOrderBuilder customerOrderBuilder,
        IQuoteConverter quoteConverter,
        IQuoteRequestService quoteRequestService,
        IDistributedLockService distributedLockService)
    {
        _customerOrderBuilder = customerOrderBuilder;
        _quoteConverter = quoteConverter;
        _quoteRequestService = quoteRequestService;
        _distributedLockService = distributedLockService;
    }

    public virtual async Task<ApproveQuoteResult> Handle(ApproveQuoteCommand request, CancellationToken cancellationToken)
    {
        // One approval per quote at a time: the status check, the order and the status change must not interleave,
        // or one proposal creates several orders. The in-process lock covers one instance (the distributed lock
        // service does not lock without Redis); the distributed lock covers several instances when Redis is configured.
        var lockKey = $"quote:approve:{request.QuoteId}";

        using (await AsyncLock.GetLockByKey(lockKey).LockAsync())
        {
            if (_distributedLockService == null)
            {
                return await ApproveAsync(request, cancellationToken);
            }

            return await _distributedLockService.ExecuteAsync(lockKey,
                () => ApproveAsync(request, cancellationToken),
                tryLockTimeout: _lockWaitTimeout,
                retryInterval: _lockRetryInterval,
                cancellationToken: cancellationToken);
        }
    }

    /// <summary>
    /// Runs while the quote's approval lock is held.
    /// </summary>
    protected virtual async Task<ApproveQuoteResult> ApproveAsync(ApproveQuoteCommand request, CancellationToken cancellationToken)
    {
        // GetByIdsAsync returns the cached instance. Work on a copy, so a failed approval does not leave
        // the cache saying "Ordered" while the database still says "Proposal sent".
        var quote = (await _quoteRequestService.GetByIdsAsync(request.QuoteId)).FirstOrDefault()?.CloneTyped();

        if (quote == null)
        {
            return null;
        }

        if (quote.Status != QuoteStatus.ProposalSent)
        {
            throw new ExecutionError($"Quote status is not '{QuoteStatus.ProposalSent}'") { Code = Constants.ValidationErrorCode };
        }

        quote.Status = QuoteStatus.Ordered;
        var cart = await _quoteConverter.ConvertToCartWithTax(quote);

        // Save the status before placing the order: a quote that is already Ordered cannot be approved again.
        // The status is not reverted when order placement throws, because the order may already be stored
        // (placement can fail after saving it); a retry would then place a second order.
        await _quoteRequestService.SaveChangesAsync(new[] { quote });

        var order = await _customerOrderBuilder.PlaceCustomerOrderFromCartAsync(cart);

        return new ApproveQuoteResult
        {
            Id = quote.Id,
            OrderId = order.Id,
        };
    }
}
