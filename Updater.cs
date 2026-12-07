using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace WalkieTalkie;

/// <summary>
/// Self-update from GitHub Releases. The release must contain an asset named "WalkieTalkie.exe"
/// and be tagged like "v1.2.0". Only the version check and download use the internet —
/// voice never leaves the local network.
/// </summary>
static class Updater
{
    public sealed record Release(Version Version, string Tag, string DownloadUrl, string? Sha256, long Size);

    const string AssetName = "WalkieTalkie.exe";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WalkieTalkie-Updater", Current.ToString()));
        return h;
    }

    public static Version Current => Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0));

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    static string ExePath => Environment.ProcessPath!;
    static string Dir => Path.GetDirectoryName(ExePath)!;
    static string NewPath => Path.Combine(Dir, "WalkieTalkie.new.exe");
    static string OldPath => Path.Combine(Dir, "WalkieTalkie.old.exe");

    /// <summary>Returns the latest release if it is newer than this copy, otherwise null.</summary>
    public static async Task<Release?> CheckAsync(string repo, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no releases yet
        resp.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
        v = Normalize(v);
        if (v <= Current) return null;

        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
            string url = a.GetProperty("browser_download_url").GetString()!;
            long size = a.GetProperty("size").GetInt64();
            string? sha = null;
            if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String)
            {
                var s = dg.GetString()!;
                if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = s[7..].ToLowerInvariant();
            }
            return new Release(v, tag, url, sha, size);
        }
        return null;
    }

    /// <summary>Downloads and verifies the new exe next to the current one. Returns its path.</summary>
    public static async Task<string> DownloadAsync(Release r, CancellationToken ct = default)
    {
        TryDelete(NewPath);
        using (var resp = await Http.GetAsync(r.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(NewPath);
            await src.CopyToAsync(dst, ct);
        }

        var bytes = new FileInfo(NewPath).Length;
        string? problem = null;
        if (r.Size > 0 && bytes != r.Size) problem = "tamanho errado";
        else
        {
            await using var f = File.OpenRead(NewPath);
            var mz = new byte[2];
            if (f.Read(mz, 0, 2) != 2 || mz[0] != 'M' || mz[1] != 'Z') problem = "não é um executável";
            else if (r.Sha256 != null)
            {
                f.Position = 0;
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
                if (hash != r.Sha256) problem = "verificação SHA-256 falhou";
            }
        }
        if (problem != null)
        {
            TryDelete(NewPath);
            throw new InvalidDataException("Download inválido: " + problem);
        }
        return NewPath;
    }

    /// <summary>Swaps the exe files and starts the new version. The caller must then exit.</summary>
    public static void ApplyAndRestart(string newExe)
    {
        TryDelete(OldPath);
        File.Move(ExePath, OldPath);      // a running exe can be renamed, just not deleted
        try
        {
            File.Move(newExe, ExePath);
            Process.Start(new ProcessStartInfo(ExePath, "--updated") { UseShellExecute = false, WorkingDirectory = Dir });
        }
        catch
        {
            // Roll back so the next start still works.
            if (!File.Exists(ExePath)) File.Move(OldPath, ExePath);
            throw;
        }
    }

    /// <summary>Removes leftovers from a previous update (the old exe may still be closing).</summary>
    public static void CleanupLater() => Task.Run(async () =>
    {
        for (int i = 0; i < 10 && (File.Exists(OldPath) || File.Exists(NewPath)); i++)
        {
            TryDelete(OldPath);
            TryDelete(NewPath);
            await Task.Delay(2000);
        }
    });

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
