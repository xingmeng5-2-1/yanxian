using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class ReleaseInfo
{
    internal Version Version;
    internal long Size;
    internal string Sha256;
}

internal static class ReleaseClient
{
    const string Project = "xingmeng5-2-1/yanxian";
    internal const string Repository = "https://github.com/" + Project;
    const string Latest = "https://api.github.com/repos/" + Project + "/releases/latest";
    const int MaxMetadata = 512 * 1024, MaxAsset = 128 * 1024 * 1024;

    static string AssetName(Version v) => "Yanxian-" + v + "-Portable-x64.exe";
    static string AssetUrl(Version v) => Repository + "/releases/download/v" + v + "/" + AssetName(v);

    internal static async Task<ReleaseInfo> CheckAsync(CancellationToken token)
    {
        using (var buffer = new MemoryStream())
        {
            await FetchAsync(null, buffer, null, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return Parse(buffer.ToArray());
        }
    }

    static ReleaseInfo Parse(byte[] data)
    {
        var invalid = new InvalidDataException("无法确认 GitHub 正式版信息，请前往发布页查看。");
        Dictionary<string, object> json;
        try
        {
            var reader = new JavaScriptSerializer { MaxJsonLength = MaxMetadata, RecursionLimit = 20 };
            json = reader.DeserializeObject(new UTF8Encoding(false, true).GetString(data)) as Dictionary<string, object>;
        }
        catch (ArgumentException) { throw invalid; }
        catch (InvalidOperationException) { throw invalid; }

        object Get(Dictionary<string, object> map, string key) =>
            map.TryGetValue(key, out var value) ? value : null;
        if (json == null || !Equals(Get(json, "draft"), false) || !Equals(Get(json, "prerelease"), false))
            throw invalid;
        string tag = Get(json, "tag_name") as string;
        if (tag == null || tag.Length < 6 || tag.Length > 18 || !Version.TryParse(tag.Substring(1), out var v)
            || v.Build < 0 || v.Revision >= 0 || tag != "v" + v
            || v.Major > 65534 || v.Minor > 65534 || v.Build > 65534
            || Get(json, "html_url") as string != Repository + "/releases/tag/" + tag)
            throw invalid;

        // Never follow an arbitrary URL or trust checksums copied into release notes.
        ReleaseInfo match = null;
        foreach (var item in Get(json, "assets") as object[] ?? Array.Empty<object>())
        {
            var asset = item as Dictionary<string, object>;
            if (asset == null || Get(asset, "name") as string != AssetName(v)) continue;
            string digest = Get(asset, "digest") as string;
            if (match != null || Get(asset, "state") as string != "uploaded"
                || Get(asset, "browser_download_url") as string != AssetUrl(v)
                || !(Get(asset, "size") is int size) || size <= 0 || size > MaxAsset
                || digest == null || !Regex.IsMatch(digest, @"\Asha256:[A-Fa-f0-9]{64}\z"))
                throw new InvalidDataException("更新文件信息或 SHA-256 摘要异常，请前往发布页查看。");
            match = new ReleaseInfo { Version = v, Size = size, Sha256 = digest.Substring(7).ToUpperInvariant() };
        }
        return match ?? throw new InvalidDataException(tag + " 未提供可在线更新的 x64 文件，请前往发布页查看。");
    }

    internal static Task DownloadAsync(ReleaseInfo release, Stream output, IProgress<int> progress, CancellationToken token)
    {
        if (release == null || release.Version == null || release.Size <= 0 || release.Size > MaxAsset)
            throw new InvalidDataException("更新信息无效，请重新检查更新。");
        return FetchAsync(release, output, progress, token);
    }

    static bool AllowedAssetHost(Uri uri) =>
        uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
        && (uri.IdnHost == "release-assets.githubusercontent.com" || uri.IdnHost == "objects.githubusercontent.com"
            || uri.IdnHost == "github-releases.githubusercontent.com");

    static async Task FetchAsync(ReleaseInfo release, Stream output, IProgress<int> progress, CancellationToken user)
    {
        user.ThrowIfCancellationRequested();
        bool metadata = release == null;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(user))
        using (var idle = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
        using (var web = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, UseProxy = true, UseCookies = false, UseDefaultCredentials = false
        }))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(metadata ? 25 : 480));
            var token = idle.Token;
            web.DefaultRequestHeaders.UserAgent.ParseAdd("Yanxian-Updater/1.0");
            if (metadata) web.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var uri = new Uri(metadata ? Latest : AssetUrl(release.Version));
            try
            {
                for (int hops = 0; ; hops++)
                {
                    idle.CancelAfter(30000);
                    using (var response = await web.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    // On .NET Framework a pending body read may ignore cancellation until the response is closed.
                    using (token.Register(response.Dispose))
                    {
                        int status = (int)response.StatusCode;
                        if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                        {
                            if (metadata || hops >= 3 || !AllowedAssetHost(response.Headers.Location))
                                throw new InvalidDataException("更新地址跳转异常，已停止请求。");
                            uri = response.Headers.Location;
                            continue;
                        }
                        if (status == 403 || status == 429)
                            throw new InvalidDataException("GitHub 暂时限制了请求，请稍后再试。");
                        if (status != 200)
                            throw new InvalidDataException("GitHub 返回 HTTP " + status + "，请稍后重试或前往发布页查看。");
                        long? length = response.Content.Headers.ContentLength;
                        if (length.HasValue && (metadata ? length > MaxMetadata : length != release.Size))
                            throw new InvalidDataException("GitHub 返回的文件大小异常，已停止下载。");
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            await CopyAsync(input, output, release, progress, idle).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        return;
                    }
                }
            }
            catch (Exception) when (user.IsCancellationRequested) { throw new OperationCanceledException(user); }
            catch (Exception) when (token.IsCancellationRequested) { throw new TimeoutException("连接 GitHub 或下载超时，请检查网络后重试。"); }
            catch (HttpRequestException) { throw new IOException("无法连接 GitHub，请检查网络或系统代理后重试。"); }
            catch (IOException) { throw new IOException("传输中断或写入失败，请检查网络和磁盘空间后重试。"); }
        }
    }

    static async Task CopyAsync(Stream input, Stream output, ReleaseInfo release, IProgress<int> progress,
        CancellationTokenSource idle)
    {
        long total = 0, max = release?.Size ?? MaxMetadata;
        int reported = -1;
        var buffer = new byte[64 * 1024];
        using (var sha = release == null ? null : SHA256.Create())
        {
            while (true)
            {
                idle.CancelAfter(30000);
                int n = await input.ReadAsync(buffer, 0, buffer.Length, idle.Token).ConfigureAwait(false);
                idle.Token.ThrowIfCancellationRequested();
                if (n == 0) break;
                if ((total += n) > max) throw new InvalidDataException("响应超过文件大小限制，已停止下载。");
                sha?.TransformBlock(buffer, 0, n, buffer, 0);
                await output.WriteAsync(buffer, 0, n, idle.Token).ConfigureAwait(false);
                int percent = (int)(total * 100 / max);
                if (percent > reported && percent < 100) progress?.Report(reported = percent);
            }
            if (release == null) return;
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (total != max || BitConverter.ToString(sha.Hash).Replace("-", "") != release.Sha256)
                throw new InvalidDataException("更新文件不完整或 SHA-256 校验失败，未安装更新。");
            progress?.Report(100);
        }
    }
}
