using NetCord;

namespace Custos.Server.Discord;

/// <summary>Gets the text of a JSON file that a user attached to a command.</summary>
public sealed class AttachmentReader(HttpClient http)
{
    /// <summary>A settings document with 4 full role lists and 1 full guild list has less than
    /// 4 KiB.</summary>
    public const int SettingsMaxBytes = 16 * 1024;

    /// <summary>A list of targets with an entry for each item of the catalog, loose and crated,
    /// has about 100 KiB.</summary>
    public const int TargetsMaxBytes = 256 * 1024;

    public async Task<(string? Text, string? Refusal)> ReadAsync(
        Attachment file,
        int maxBytes,
        CancellationToken cancellationToken
    )
    {
        if (file.Size > maxBytes)
            return (null, $"The file is larger than {maxBytes} bytes.");

        try
        {
            return (await http.GetStringAsync(file.Url, cancellationToken), null);
        }
        catch (HttpRequestException)
        {
            return (null, "The server could not get the file from Discord. Try again.");
        }
    }
}
