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
    private readonly ICustomerOrderBuilder _customerOrderBuilder;
    private readonly IQuoteConverter _quoteConverter;
    private readonly IQuoteRequestService _quoteRequestService;
    private readonly IDistributedLock _distributedLock;

    public ApproveQuoteCommandHandler(ICustomerOrderBuilder customerOrderBuilder,
        IQuoteConverter quoteConverter,
        IQuoteRequestService quoteRequestService,
        IDistributedLock distributedLock)
    {
        _customerOrderBuilder = customerOrderBuilder;
        _quoteConverter = quoteConverter;
        _quoteRequestService = quoteRequestService;
        _distributedLock = distributedLock;
    }

    [Obsolete("Use the constructor with IDistributedLock. Without it, parallel approvals are serialized only within one platform instance.", DiagnosticId = "VC0016", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
    public ApproveQuoteCommandHandler(ICustomerOrderBuilder customerOrderBuilder,
        IQuoteConverter quoteConverter,
        IQuoteRequestService quoteRequestService)
        : this(customerOrderBuilder, quoteConverter, quoteRequestService, distributedLock: null)
    {
    }

    public virtual async Task<ApproveQuoteResult> Handle(ApproveQuoteCommand request, CancellationToken cancellationToken)
    {
        // One approval per quote at a time: the status check, the order and the status change must not interleave,
        // or one proposal creates several orders.
        var lockKey = $"quote:approve:{request.QuoteId}";

        if (_distributedLock != null)
        {
            await using var handle = await _distributedLock.AcquireAsync(lockKey, cancellationToken: cancellationToken);
            return await ApproveAsync(request, cancellationToken);
        }

        using (await AsyncLock.GetLockByKey(lockKey).LockAsync())
        {
            return await ApproveAsync(request, cancellationToken);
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
        await _quoteRequestService.SaveChangesAsync([quote]);

        var order = await _customerOrderBuilder.PlaceCustomerOrderFromCartAsync(cart);

        return new ApproveQuoteResult
        {
            Id = quote.Id,
            OrderId = order.Id,
        };
    }
}
