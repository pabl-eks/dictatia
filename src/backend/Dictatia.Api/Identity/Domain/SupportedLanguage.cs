namespace Dictatia.Api.Identity.Domain;

public static class SupportedLanguage
{
    public const string English = "en";
    public const string Spanish = "es-ES";

    public static bool IsSupported(string? language) => language is English or Spanish;

    public static string OrEnglish(string? language) => IsSupported(language) ? language! : English;
}
