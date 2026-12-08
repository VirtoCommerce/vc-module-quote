using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using VirtoCommerce.FileExperienceApi.Core.Services;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.QuoteModule.Core.Models;
using VirtoCommerce.QuoteModule.Core.Services;
using VirtoCommerce.QuoteModule.Data.Validation;
using VirtoCommerce.QuoteModule.Web.Controllers.Api;
using VirtoCommerce.ShippingModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Services;
using Xunit;

namespace VirtoCommerce.QuoteModule.Tests;

public class QuoteModuleControllerTests
{
    private const string ExistingQuoteId = "existing-quote";
    private const string UnsafeUrl = "javascript:alert(1)";
    private const string FileUrl = "/api/files/file-1";

    private readonly Mock<IQuoteRequestService> _quoteRequestService = new();
    private readonly QuoteModuleController _controller;

    public QuoteModuleControllerTests()
    {
        _quoteRequestService
            .Setup(x => x.GetByIdsAsync(It.IsAny<string[]>()))
            .ReturnsAsync((string[] ids) => ids
                .Where(id => id == ExistingQuoteId)
                .Select(id => new QuoteRequest { Id = id })
                .ToList());

        _controller = new QuoteModuleController(
            _quoteRequestService.Object,
            Mock.Of<IQuoteTotalsCalculator>(),
            Mock.Of<IStoreService>(),
            Mock.Of<IShippingMethodsSearchService>(),
            Mock.Of<IQuoteConverter>(),
            Mock.Of<ICustomerOrderBuilder>(),
            Mock.Of<IFileUploadService>(),
            new QuoteRequestValidator());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("new-quote")]
    public async Task Create_NewQuote_Saves(string id)
    {
        // Arrange
        var quote = GetQuote(id, FileUrl);

        // Act
        var result = await _controller.Create(quote);

        // Assert
        result.Result.Should().BeOfType<OkObjectResult>();
        VerifySaved(Times.Once());
    }

    [Fact]
    public async Task Create_ExistingId_ReturnsConflictAndDoesNotSave()
    {
        // Arrange
        var quote = GetQuote(ExistingQuoteId, FileUrl);

        // Act
        var result = await _controller.Create(quote);

        // Assert
        result.Result.Should().BeOfType<ConflictResult>();
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task Create_UnsafeAttachmentUrl_ReturnsBadRequestAndDoesNotSave()
    {
        // Arrange
        var quote = GetQuote(id: null, attachmentUrl: UnsafeUrl);

        // Act
        var result = await _controller.Create(quote);

        // Assert
        result.Result.Should().BeOfType<BadRequestObjectResult>();
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task Update_UnsafeConfigurationFileUrl_ReturnsBadRequestAndDoesNotSave()
    {
        // Arrange
        var quote = GetQuote(ExistingQuoteId, FileUrl, configurationFileUrl: UnsafeUrl);

        // Act
        var result = await _controller.Update(quote);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task Update_UnsafeAttachmentUrl_ReturnsBadRequestAndDoesNotSave()
    {
        // Arrange
        var quote = GetQuote(ExistingQuoteId, UnsafeUrl);

        // Act
        var result = await _controller.Update(quote);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>();
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task CreateAndUpdate_NoBody_ReturnBadRequest()
    {
        // Act
        var createResult = await _controller.Create(null);
        var updateResult = await _controller.Update(null);

        // Assert
        createResult.Result.Should().BeOfType<BadRequestObjectResult>();
        updateResult.Should().BeOfType<BadRequestObjectResult>();
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task Update_SafeUrls_Saves()
    {
        // Arrange
        var quote = GetQuote(ExistingQuoteId, FileUrl, configurationFileUrl: "https://example.com/file.pdf");

        // Act
        var result = await _controller.Update(quote);

        // Assert
        result.Should().BeOfType<NoContentResult>();
        VerifySaved(Times.Once());
    }

    private void VerifySaved(Times times)
    {
        _quoteRequestService.Verify(x => x.SaveChangesAsync(It.IsAny<QuoteRequest[]>()), times);
    }

    private static QuoteRequest GetQuote(string id, string attachmentUrl, string configurationFileUrl = FileUrl)
    {
        return new QuoteRequest
        {
            Id = id,
            Attachments = new List<QuoteAttachment> { new() { Name = "file.pdf", Url = attachmentUrl } },
            Items = new List<QuoteItem>
            {
                new()
                {
                    ConfigurationItems = new List<QuoteConfigurationItem>
                    {
                        new() { Files = new List<QuoteConfigurationItemFile> { new() { Name = "file.pdf", Url = configurationFileUrl } } },
                    },
                },
            },
        };
    }
}
