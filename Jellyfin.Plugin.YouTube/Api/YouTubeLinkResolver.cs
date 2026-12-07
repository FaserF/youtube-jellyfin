using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.YouTube.Api;

public enum YouTubeLinkKind
{
    None,
    Video,
    Channel,
    Playlist,
    Handle
}

public sealed record ResolvedYouTubeLink(YouTubeLinkKind Kind, string Value);

/// <summary>
/// Parses YouTube URLs (watch, youtu.be, shorts, music.youtube.com, channel, @handle, playlist)
/// and raw video/channel/playlist IDs.
/// </summary>
public static class YouTubeLinkResolver
{
    private static readonly Regex WatchRegex = new(@"(?:youtube\.com|music\.youtube\.com)/(?:watch\?(?:.*&)?v=|shorts/|live/|embed/)([a-zA-Z0-9_-]{11})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ShortUrlRegex = new(@"youtu\.be/([a-zA-Z0-9_-]{11})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PlaylistRegex = new(@"[?&]list=([a-zA-Z0-9_-]{10,64})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ChannelIdRegex = new(@"youtube\.com/channel/(UC[a-zA-Z0-9_-]{20,28})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HandleRegex = new(@"(?:youtube\.com/|^)(@[a-zA-Z0-9._-]{2,64})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RawVideoIdRegex = new(@"^[a-zA-Z0-9_-]{11}$", RegexOptions.Compiled);
    private static readonly Regex RawChannelIdRegex = new(@"^UC[a-zA-Z0-9_-]{20,28}$", RegexOptions.Compiled);

    public static ResolvedYouTubeLink Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.None, string.Empty);
        }

        var text = input.Trim();

        var mWatch = WatchRegex.Match(text);
        if (mWatch.Success)
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Video, mWatch.Groups[1].Value);
        }

        var mShort = ShortUrlRegex.Match(text);
        if (mShort.Success)
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Video, mShort.Groups[1].Value);
        }

        var mList = PlaylistRegex.Match(text);
        if (mList.Success && !text.Contains("watch?", StringComparison.OrdinalIgnoreCase))
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Playlist, mList.Groups[1].Value);
        }

        var mChan = ChannelIdRegex.Match(text);
        if (mChan.Success)
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Channel, mChan.Groups[1].Value);
        }

        var mHandle = HandleRegex.Match(text);
        if (mHandle.Success)
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Handle, mHandle.Groups[1].Value);
        }

        if (mList.Success)
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Playlist, mList.Groups[1].Value);
        }

        if (RawChannelIdRegex.IsMatch(text))
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Channel, text);
        }

        if (RawVideoIdRegex.IsMatch(text) && (text.Contains('-') || text.Contains('_') || text.Any(char.IsDigit)))
        {
            return new ResolvedYouTubeLink(YouTubeLinkKind.Video, text);
        }

        return new ResolvedYouTubeLink(YouTubeLinkKind.None, string.Empty);
    }
}
