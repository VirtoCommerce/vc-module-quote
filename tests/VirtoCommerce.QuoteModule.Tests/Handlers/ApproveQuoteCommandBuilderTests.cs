using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.QuoteModule.Core.Models;
using VirtoCommerce.QuoteModule.ExperienceApi.Aggregates;
using VirtoCommerce.QuoteModule.ExperienceApi.Authorization;
using VirtoCommerce.QuoteModule.ExperienceApi.Commands;
using VirtoCommerce.QuoteModule.ExperienceApi.Queries;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Security.Authorization;
using Xunit;

namespace VirtoCommerce.QuoteModule.Tests.Handlers;

/// <summary>
/// approveQuoteRequest must authorize the caller against the quote, like every other quote mutation.
/// </summary>
public class ApproveQuoteCommandBuilderTests
{
    private const string QuoteId = "quote-1";

    [Fact]
    public async Task BeforeMediatorSend_CallerCannotAccessQuote_Forbidden()
    {
        // Arrange
        var quote = new QuoteAggregate { Model = new QuoteRequest { Id = QuoteId, CustomerId = "owner" } };
        var authorizationService = GetAuthorizationService(succeeded: false);
        var builder = new TestApproveQuoteCommandBuilder(authorizationService.Object);
        var context = GetContext(GetMediator(quote).Object, GetPrincipal("other-customer"));

        // Act
        var exception = await Assert.ThrowsAsync<AuthorizationError>(() => builder.CallBeforeMediatorSend(context, new ApproveQuoteCommand { QuoteId = QuoteId }));

        // Assert
        exception.Code.Should().Be(AuthorizationError.Forbidden().Code);
        authorizationService.Verify(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), quote, It.Is<IEnumerable<IAuthorizationRequirement>>(r => ContainsQuoteRequirement(r))), Times.Once);
    }

    [Fact]
    public async Task BeforeMediatorSend_AnonymousCaller_AccessDenied()
    {
        // Arrange
        var quote = new QuoteAggregate { Model = new QuoteRequest { Id = QuoteId, CustomerId = "owner" } };
        var builder = new TestApproveQuoteCommandBuilder(GetAuthorizationService(succeeded: false).Object);
        var context = GetContext(GetMediator(quote).Object, new ClaimsPrincipal(new ClaimsIdentity()));

        // Act
        var exception = await Assert.ThrowsAsync<AuthorizationError>(() => builder.CallBeforeMediatorSend(context, new ApproveQuoteCommand { QuoteId = QuoteId }));

        // Assert
        exception.Code.Should().Be(AuthorizationError.AnonymousAccessDenied().Code);
    }

    [Fact]
    public async Task BeforeMediatorSend_QuoteNotFound_Forbidden()
    {
        // Arrange: an unknown id must not be distinguishable from someone else's quote
        var builder = new TestApproveQuoteCommandBuilder(GetAuthorizationService(succeeded: false).Object);
        var context = GetContext(GetMediator(quote: null).Object, GetPrincipal("other-customer"));

        // Act
        var act = () => builder.CallBeforeMediatorSend(context, new ApproveQuoteCommand { QuoteId = "missing" });

        // Assert
        await act.Should().ThrowAsync<AuthorizationError>();
    }

    [Fact]
    public async Task BeforeMediatorSend_CallerCanAccessQuote_NoError()
    {
        // Arrange
        var quote = new QuoteAggregate { Model = new QuoteRequest { Id = QuoteId, CustomerId = "owner" } };
        var mediator = GetMediator(quote);
        var builder = new TestApproveQuoteCommandBuilder(GetAuthorizationService(succeeded: true).Object);
        var context = GetContext(mediator.Object, GetPrincipal("owner"));

        // Act
        await builder.CallBeforeMediatorSend(context, new ApproveQuoteCommand { QuoteId = QuoteId });

        // Assert
        mediator.Verify(x => x.Send(It.Is<QuoteQuery>(q => q.Id == QuoteId), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static bool ContainsQuoteRequirement(IEnumerable<IAuthorizationRequirement> requirements)
    {
        foreach (var requirement in requirements)
        {
            if (requirement is QuoteAuthorizationRequirement)
            {
                return true;
            }
        }

        return false;
    }

    private static Mock<IAuthorizationService> GetAuthorizationService(bool succeeded)
    {
        var service = new Mock<IAuthorizationService>();
        service
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<IEnumerable<IAuthorizationRequirement>>()))
            .ReturnsAsync(succeeded ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        return service;
    }

    private static Mock<IMediator> GetMediator(QuoteAggregate quote)
    {
        var mediator = new Mock<IMediator>();
        mediator
            .Setup(x => x.Send(It.IsAny<QuoteQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(quote);
        return mediator;
    }

    private static ClaimsPrincipal GetPrincipal(string userId)
    {
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], authenticationType: "Bearer"));
    }

    private static ResolveFieldContext GetContext(IMediator mediator, ClaimsPrincipal principal)
    {
        var services = new ServiceCollection().AddSingleton(mediator).BuildServiceProvider();

        return new ResolveFieldContext
        {
            RequestServices = services,
            UserContext = new GraphQLUserContext(principal),
        };
    }

    private sealed class TestApproveQuoteCommandBuilder(IAuthorizationService authorizationService) : ApproveQuoteCommandBuilder(authorizationService)
    {
        public Task CallBeforeMediatorSend(IResolveFieldContext<object> context, ApproveQuoteCommand request)
        {
            return BeforeMediatorSend(context, request);
        }
    }
}
