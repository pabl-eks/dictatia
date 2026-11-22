using System.Globalization;
using System.Resources;
using Dictatia.Api.Identity.Domain;

namespace Dictatia.Api.Identity.Application;

internal static class IdentityEmailText
{
    private static readonly ResourceManager Resources = new(
        "Dictatia.Api.Identity.Resources.IdentityEmailResources",
        typeof(IdentityEmailText).Assembly);

    public static string Get(string key, string? preferredLanguage, params object[] arguments)
    {
        var culture = CultureInfo.GetCultureInfo(SupportedLanguage.OrEnglish(preferredLanguage));
        var template = Resources.GetString(key, culture)
            ?? throw new InvalidOperationException($"Email resource '{key}' is missing for '{culture.Name}'.");
        return string.Format(CultureInfo.InvariantCulture, template, arguments);
    }

    public static string FormatUtcDateTime(DateTime value, string? preferredLanguage)
    {
        var culture = CultureInfo.GetCultureInfo(SupportedLanguage.OrEnglish(preferredLanguage));
        return $"{value.ToUniversalTime().ToString("f", culture)} UTC";
    }
}
