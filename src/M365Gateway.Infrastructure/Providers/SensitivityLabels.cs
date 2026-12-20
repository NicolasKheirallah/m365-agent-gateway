using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>The outcome of one label read. <see cref="Determined"/> false means the labels are unknown, not that there are none.</summary>
internal sealed record SensitivityLabelReading(bool Determined, IReadOnlyList<string> LabelIds);

/// <summary>
/// Reads the sensitivity labels of one drive item (AGW-SPO-007) with Learn's
/// <c>POST /drives/{drive-id}/items/{item-id}/extractSensitivityLabels</c>. Learn documents no request body and a 200
/// response of <c>{"value":{"labels":[{"sensitivityLabelId":"..."}]}}</c>, and a 423 Locked answer when the file is
/// encrypted and cannot be opened. Any answer that is not a well-formed success is reported as undetermined. Learn lists
/// Files.Read.All as the least-privileged delegated permission for this action; Files.Read is not in its table.
/// The POST is sent once: the Graph read retry handler retries only GET requests.
/// </summary>
internal static class SensitivityLabelReader
{
    public const int MaxLabelsPerItem = 50;
    private const int MaxResponseBytes = 64 * 1024;

    public static async Task<SensitivityLabelReading> ReadAsync(
        HttpMessageInvoker http,
        Uri graphBase,
        string driveId,
        string itemId,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var url = new Uri(
            $"{graphBase.AbsoluteUri.TrimEnd('/')}/drives/{Uri.EscapeDataString(driveId)}/items/{Uri.EscapeDataString(itemId)}/extractSensitivityLabels",
            UriKind.Absolute);
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK) return Undetermined;

        var body = await ReadBoundedAsync(response.Content, MaxResponseBytes, cancellationToken);
        return body is null ? Undetermined : Parse(body);
    }

    private static SensitivityLabelReading Parse(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("value", out var result) || result.ValueKind != JsonValueKind.Object) return Undetermined;
            if (!result.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Array) return Undetermined;

            var ids = new List<string>();
            foreach (var label in labels.EnumerateArray())
            {
                if (ids.Count >= MaxLabelsPerItem) return Undetermined;
                if (label.ValueKind != JsonValueKind.Object ||
                    !label.TryGetProperty("sensitivityLabelId", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    !Guid.TryParse(idElement.GetString(), out var id))
                {
                    return Undetermined;
                }
                ids.Add(id.ToString("D"));
            }
            return new SensitivityLabelReading(true, ids);
        }
        catch (JsonException)
        {
            return Undetermined;
        }
    }

    private static SensitivityLabelReading Undetermined => new(false, []);

    /// <summary>Reads the whole body, or returns null as soon as it would exceed <paramref name="maxBytes"/>.</summary>
    internal static async Task<byte[]?> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is { } declared && declared > maxBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0) break;
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}

/// <summary>
/// Decides whether a file may be read under the sensitivity-label settings (AGW-SPO-007). It fails closed: the read is
/// refused when a blocked label applies or the label cannot be determined while enforcement is on. A failed label call
/// throws, so it is never treated as "no label".
/// </summary>
internal static class SensitivityLabelGate
{
    public const string NotEnforced = "not_enforced";
    public const string Passed = "passed";
    public const string BlockedCode = "sensitivity_label_blocked";
    public const string UndeterminableCode = "sensitivity_label_undeterminable";

    /// <summary>Returns the label-check status for the output. Throws <see cref="ProviderException"/> to refuse.</summary>
    public static async Task<string> EnforceAsync(
        SensitivityLabelSettings settings,
        Func<CancellationToken, Task<SensitivityLabelReading>> read,
        CancellationToken cancellationToken)
    {
        if (!settings.Enforce) return NotEnforced;

        var reading = await read(cancellationToken);
        if (!reading.Determined)
        {
            throw new ProviderException(UndeterminableCode, "The sensitivity label of this file could not be determined, so the file was not read.");
        }

        var blocked = NormalizeAll(settings.BlockedLabelIds);
        if (reading.LabelIds.Any(blocked.Contains))
        {
            throw new ProviderException(BlockedCode, "A sensitivity label that this gateway blocks applies to this file, so the file was not read.");
        }
        return Passed;
    }

    /// <summary>Canonical lower-case GUID strings. Entries that are not GUIDs are dropped; the configuration validator rejects them first.</summary>
    internal static HashSet<string> NormalizeAll(IEnumerable<string> ids) =>
        ids.Select(id => Guid.TryParse(id, out var guid) ? guid.ToString("D") : null)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
}
