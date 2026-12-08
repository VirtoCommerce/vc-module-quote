using System;
using System.Linq;
using System.Text.RegularExpressions;
using FluentValidation;
using VirtoCommerce.QuoteModule.Core.Models;

namespace VirtoCommerce.QuoteModule.Data.Validation;

public class QuoteRequestValidator : AbstractValidator<QuoteRequest>
{
    private const string UrlErrorMessage = "'{PropertyName}' must be a relative URL or an absolute http or https URL.";

    // C0 control characters and the space (U+0000..U+0020)
    private static readonly char[] _controlOrSpaceCharacters = Enumerable.Range(0, ' ' + 1).Select(x => (char)x).ToArray();

    private static readonly Regex _schemeRegex = new(@"^[a-zA-Z][a-zA-Z0-9+.\-]*:", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public QuoteRequestValidator()
    {
        // File URLs are opened by the back office, so a stored URL must not carry another scheme (such as javascript:)
        RuleForEach(quote => quote.Attachments)
            .ChildRules(attachment => attachment.RuleFor(x => x.Url).Must(BeRelativeOrWebUrl).WithMessage(UrlErrorMessage));

        RuleForEach(quote => quote.Items)
            .ChildRules(item => item.RuleForEach(x => x.ConfigurationItems)
                .ChildRules(configurationItem => configurationItem.RuleForEach(x => x.Files)
                    .ChildRules(file => file.RuleFor(x => x.Url).Must(BeRelativeOrWebUrl).WithMessage(UrlErrorMessage))));
    }

    /// <summary>
    /// Browsers drop tabs and line breaks anywhere in a URL and control characters and spaces around it,
    /// so the scheme is read after the same cleanup.
    /// </summary>
    private static bool BeRelativeOrWebUrl(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return true;
        }

        var normalizedUrl = new string(url.Where(c => c is not ('\t' or '\n' or '\r')).ToArray()).Trim(_controlOrSpaceCharacters);

        if (!_schemeRegex.IsMatch(normalizedUrl))
        {
            return true;
        }

        return Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
