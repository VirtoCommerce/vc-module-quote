using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
using Moq;
using VirtoCommerce.QuoteModule.Core.Models;
using VirtoCommerce.QuoteModule.ExperienceApi.Aggregates;
using VirtoCommerce.QuoteModule.ExperienceApi.Schemas;
using VirtoCommerce.Xapi.Core.Services;
using Xunit;

namespace VirtoCommerce.QuoteModule.Tests;

public class QuoteTypeTests
{
    [Fact]
    public async Task InnerComment_IsDeprecatedAndNeverReturned()
    {
        // Arrange
        var type = new QuoteType(Mock.Of<IDynamicPropertyResolverService>());
        var field = type.GetField(nameof(QuoteRequest.InnerComment));
        var context = new ResolveFieldContext
        {
            Source = new QuoteAggregate { Model = new QuoteRequest { InnerComment = "internal note" } },
        };

        // Act
        var value = await field.Resolver!.ResolveAsync(context);

        // Assert
        field.DeprecationReason.Should().NotBeNullOrEmpty();
        value.Should().BeNull();
    }
}
