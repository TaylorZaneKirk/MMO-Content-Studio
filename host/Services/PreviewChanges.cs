using System.Text.Json;
using MMO.ContentStudio.AuthoringHost.Contracts;

namespace MMO.ContentStudio.AuthoringHost.Services;

internal static class PreviewChanges
{
    // Only proposed fields participate, in their serialized order. A missing
    // previous field has no value, while an explicit JSON null is still a value.
    internal static IEnumerable<(string Field, JsonElement? Before, JsonElement After)> CompareJsonFields(
        JsonElement before, JsonElement after)
    {
        foreach (var field in after.EnumerateObject())
        {
            if (before.ValueKind != JsonValueKind.Object || !before.TryGetProperty(field.Name, out var previous))
            {
                yield return (field.Name, null, field.Value.Clone());
            }
            else if (previous.GetRawText() != field.Value.GetRawText())
            {
                yield return (field.Name, previous.Clone(), field.Value.Clone());
            }
        }
    }

    internal static void AddChange(
        ICollection<AuthoringChange> changes,
        string field,
        string? before,
        string? after)
    {
        if (!string.Equals(before, after, StringComparison.Ordinal))
        {
            changes.Add(new AuthoringChange(field, before, after));
        }
    }
}
