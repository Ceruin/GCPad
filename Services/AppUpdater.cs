using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;

namespace GCPad.Services;

public sealed record UpdateInfo(string CurrentVersion, string LatestVersion,
    string ReleaseUrl, string DownloadUrl, bool IsAvailable);

public sealed record StagedUpdate(string PayloadPath, string StagingRoot);

/// <summary>Checks GitHub Releases and stages the latest Windows build for installation.</summary>
public sealed class AppUpdater
{
    private static readonly HttpClient Client = CreateClient();
    private const string LatestReleaseUrl = "https://api.github.com/repos/Ceruin/GCPad/releases/latest";

    /// <summary>Gets the latest Windows release and compares it with this app's version.</summary>
    public async Task<UpdateInfo> CheckAsync(CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await Client.GetAsync(LatestReleaseUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        GitHubRelease release = await response.Content.ReadFromJsonAsync<GitHubRelease>(cancellationToken)
            ?? throw new InvalidDataException("GitHub returned an empty release response.");

        string versionText = release.TagName.TrimStart('v', 'V');
        if (!Version.TryParse(versionText, out Version? latestVersion))
            throw new InvalidDataException($"Release tag '{release.TagName}' is not a supported version.");

        GitHubAsset? asset = release.Assets.FirstOrDefault(item =>
            item.Name.EndsWith("win-x64.zip", StringComparison.OrdinalIgnoreCase));
        if (asset is null)
            throw new InvalidDataException("The latest release does not include a Windows x64 package.");

        Version currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
        return new UpdateInfo(currentVersion.ToString(3), latestVersion.ToString(3), release.HtmlUrl,
            asset.DownloadUrl, latestVersion > currentVersion);
    }

    /// <summary>Downloads and validates the release package beside the app for a same-volume install.</summary>
    public async Task<StagedUpdate> DownloadAndStageAsync(UpdateInfo update,
        CancellationToken cancellationToken = default)
    {
        string installPath = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string parentPath = Directory.GetParent(installPath)?.FullName
            ?? throw new InvalidOperationException("Could not locate the app installation folder.");
        string stagingRoot = Path.Combine(parentPath, $".gcpad-update-{Guid.NewGuid():N}");
        string archivePath = Path.Combine(Path.GetTempPath(), $"GCPad-{Guid.NewGuid():N}.zip");

        try
        {
            using HttpResponseMessage response = await Client.GetAsync(update.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using (Stream input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (FileStream output = File.Create(archivePath))
                await input.CopyToAsync(output, cancellationToken);

            Directory.CreateDirectory(stagingRoot);
            ZipFile.ExtractToDirectory(archivePath, stagingRoot);
            string[] executablePaths = Directory.GetFiles(stagingRoot, "GCPad.exe", SearchOption.AllDirectories);
            if (executablePaths.Length != 1)
                throw new InvalidDataException("The update package must contain exactly one GCPad.exe.");

            string payloadPath = Path.GetDirectoryName(executablePaths[0])!;
            if (!File.Exists(Path.Combine(payloadPath, "wwwroot", "index.html")))
                throw new InvalidDataException("The update package is missing the app UI files.");

            return new StagedUpdate(payloadPath, stagingRoot);
        }
        catch
        {
            if (Directory.Exists(stagingRoot))
                Directory.Delete(stagingRoot, recursive: true);
            throw;
        }
        finally
        {
            if (File.Exists(archivePath))
                File.Delete(archivePath);
        }
    }

    private static HttpClient CreateClient()
    {
        HttpClient client = new();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GCPad", "0.4.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = "";

        [JsonPropertyName("assets")]
        public List<GitHubAsset> Assets { get; set; } = new();
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("browser_download_url")]
        public string DownloadUrl { get; set; } = "";
    }
}
