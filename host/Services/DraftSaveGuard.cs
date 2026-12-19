// Preview, save and the locked write must agree on the same target.
namespace MMO.ContentStudio.AuthoringHost.Services;

internal static class DraftSaveGuard
{
    public static bool Matches(bool createNew, DateTimeOffset? expected, DateTimeOffset? current) =>
        createNew
            ? expected is null && current is null
            : expected is not null && expected == current;
}
