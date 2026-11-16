namespace HezbClean.App.Infrastructure;

using HezbClean.Core.LinkGuard;

public static class LinkGuardText
{
    public static string Reason(LinkReason reason)
    {
        var template = LocalizationService.T(reason.Key);
        try
        {
            return string.Format(template, reason.Argument ?? string.Empty);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public static string Risk(LinkRisk risk) => LocalizationService.T($"Link.Risk.{risk}");
}
