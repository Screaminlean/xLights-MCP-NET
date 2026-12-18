using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using XLightsMcp.Config;
using XLightsMcp.Fpp;

namespace XLightsMcp.Tools;

/// <summary>
/// Falcon Pi Player tools, mirroring upstream's. The player's address comes from config.json's <c>fpp</c> section
/// (host, port, timeout). Like upstream, connection problems are returned as <c>{"error": ...}</c> results.
/// Parameter names are snake_case because the SDK publishes them as written, and clients expect upstream's names.
/// </summary>
internal class FppTools(ConfigStore store)
{
    private FppClient Client() => new(store.Current.Fpp);

    [McpServerTool(Name = "fpp_status", ReadOnly = true)]
    [Description(
        "Check Falcon Pi Player connection status and current state. " +
        "Returns FPP version, current playlist, scheduler state, etc.")]
    public Task<JsonNode?> FppStatus() => Client().StatusAsync();

    [McpServerTool(Name = "fpp_upload_sequence")]
    [Description("Upload a sequence (.fseq) and optional audio to Falcon Pi Player.")]
    public Task<JsonObject> FppUploadSequence(
        [Description("Path to the .fseq file to upload")] string fseq_path,
        [Description("Optional path to the audio file (.mp3/.ogg)")] string? audio_path = null) =>
        Client().UploadAsync(fseq_path, audio_path);

    [McpServerTool(Name = "fpp_list_playlists", ReadOnly = true)]
    [Description("List all playlists on the Falcon Pi Player.")]
    public Task<JsonNode?> FppListPlaylists() => Client().PlaylistsAsync();

    [McpServerTool(Name = "fpp_start_playlist")]
    [Description("Start a playlist on the Falcon Pi Player.")]
    public Task<JsonNode?> FppStartPlaylist(
        [Description("Name of the playlist to start")] string playlist_name,
        [Description("Whether to loop the playlist")] bool repeat = false) =>
        Client().StartPlaylistAsync(playlist_name, repeat);

    [McpServerTool(Name = "fpp_stop")]
    [Description("Stop current playback on the Falcon Pi Player.")]
    public Task<JsonNode?> FppStop() => Client().StopAsync();
}
