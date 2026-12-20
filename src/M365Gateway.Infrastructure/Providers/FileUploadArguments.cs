using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// AGW-SPO-006. Argument checks shared by the Graph provider and the synthetic mock, so both refuse the same inputs before
/// any request or synthetic result. Identifiers exclude "/", ":" and "." so that no identifier can add a path segment or
/// name a parent. The file name is a plain base name with one allow-listed text extension. The base cannot contain a
/// dot, a separator or a leading space, so names such as "..", ".hidden" or "a.exe.txt" are impossible.
/// </summary>
internal static class FileUploadArguments
{
    /// <summary>The text extensions an upload may create. Matched case-sensitively, the same way the schema matches them.</summary>
    public static readonly string[] AllowedExtensions = [".txt", ".md", ".csv", ".json"];

    private static readonly Regex Identifier = new(@"^[A-Za-z0-9_!=+,-]{1,512}\z", RegexOptions.CultureInvariant);
    private static readonly Regex FileName = new(@"^[A-Za-z0-9][A-Za-z0-9 _-]{0,111}\.(txt|md|csv|json)\z", RegexOptions.CultureInvariant);

    /// <summary>The drive identifier. Letters, digits and <c>_!=+,-</c> only.</summary>
    public static string DriveId(JsonElement args) => RequiredIdentifier(args, "drive_id");

    /// <summary>The identifier of the folder that receives the new file. It must be a folder item, not a path.</summary>
    public static string ParentId(JsonElement args) => RequiredIdentifier(args, "parent_id");

    /// <summary>A plain file name: a letter or digit, then letters, digits, spaces, underscores or hyphens, then one allowed extension.</summary>
    public static string Name(JsonElement args)
    {
        var name = RequiredString(args, "file_name");
        if (name.Length > 120 || !FileName.IsMatch(name))
        {
            throw Invalid("file_name must be a plain name of letters, digits, spaces, hyphens or underscores, ending in .txt, .md, .csv or .json.");
        }
        return name;
    }

    /// <summary>
    /// The text to upload. It must not be empty, and its UTF-8 size must not exceed <paramref name="maxBytes"/>. The size is
    /// checked in bytes, not characters, before anything is sent.
    /// </summary>
    public static string ContentText(JsonElement args, int maxBytes)
    {
        var text = RequiredString(args, "content_text");
        if (text.Length == 0) throw Invalid("content_text must not be empty.");
        if (Encoding.UTF8.GetByteCount(text) > maxBytes)
        {
            throw new ProviderException("file_too_large", "The text is larger than the gateway's upload limit, so nothing was sent.");
        }
        return text;
    }

    private static string RequiredIdentifier(JsonElement args, string name)
    {
        var value = RequiredString(args, name);
        if (!Identifier.IsMatch(value))
        {
            throw Invalid($"{name} must be 1-512 letters, digits or one of _!=+,- characters.");
        }
        return value;
    }

    private static string RequiredString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} is required.");
        }
        return value.GetString() ?? throw Invalid($"{name} is required.");
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
}
