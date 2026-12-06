using System.Collections.Generic;
using FluentAssertions;
using VirtoCommerce.QuoteModule.Core.Models;
using VirtoCommerce.QuoteModule.Data.Validation;
using Xunit;

namespace VirtoCommerce.QuoteModule.Tests;

public class QuoteRequestValidatorTests
{
    private readonly QuoteRequestValidator _validator = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/api/files/file-1")]
    [InlineData("catalog/file.pdf")]
    [InlineData("//cdn.example.com/file.pdf")]
    [InlineData("http://example.com/file.pdf")]
    [InlineData("https://example.com/file.pdf")]
    [InlineData("HTTPS://example.com/file.pdf")]
    public void Validate_RelativeOrWebUrl_IsValid(string url)
    {
        _validator.Validate(GetQuote(url, url)).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData(" javascript:alert(1)")]
    [InlineData("java\tscript:alert(1)")]
    [InlineData("java\nscript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("file:///etc/passwd")]
    public void Validate_OtherScheme_IsInvalid(string url)
    {
        _validator.Validate(GetQuote(attachmentUrl: url, configurationFileUrl: null)).IsValid.Should().BeFalse();
        _validator.Validate(GetQuote(attachmentUrl: null, configurationFileUrl: url)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_NoCollections_IsValid()
    {
        var quote = new QuoteRequest { Attachments = null, Items = new List<QuoteItem> { new() { ConfigurationItems = null } } };

        _validator.Validate(quote).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_NullElements_IsValid()
    {
        var quote = new QuoteRequest
        {
            Attachments = new List<QuoteAttachment> { null },
            Items = new List<QuoteItem>
            {
                null,
                new() { ConfigurationItems = new List<QuoteConfigurationItem> { null, new() { Files = new List<QuoteConfigurationItemFile> { null } } } },
            },
        };

        _validator.Validate(quote).IsValid.Should().BeTrue();
    }

    private static QuoteRequest GetQuote(string attachmentUrl, string configurationFileUrl)
    {
        return new QuoteRequest
        {
            Attachments = new List<QuoteAttachment> { new() { Url = attachmentUrl } },
            Items = new List<QuoteItem>
            {
                new()
                {
                    ConfigurationItems = new List<QuoteConfigurationItem>
                    {
                        new() { Files = new List<QuoteConfigurationItemFile> { new() { Url = configurationFileUrl } } },
                    },
                },
            },
        };
    }
}
