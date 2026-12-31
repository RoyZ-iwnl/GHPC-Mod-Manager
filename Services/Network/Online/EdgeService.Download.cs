using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Resources;

namespace GHPC_Mod_Manager.Services.Network;

public sealed partial class EdgeService
{
    private sealed record Manifest(bool MirrorAvailable, string Status, string TagName, bool Prerelease, Asset[] Assets);
    private sealed record Asset(long Id, string DownloadUrl, string Name, long Size, string? Digest,
        string MirrorState, bool Required, string MirrorSha256);
    private sealed record Session(string SessionId, long AssetId, string FileName, long Size, string Sha256, Chunk[] Chunks);
    private sealed record Chunk(int Index, int Size, string Sha256);
    private sealed record Ticket(string Grant, string SessionId, int ChunkIndex);
    private sealed record Quota(int RetryAfterSeconds);

    // 同一文件共享续传目录，避免并发重试重复扣量。固定锁数量避免长期持有历史摘要。
    private readonly SemaphoreSlim[] _fileLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    private static bool Matches(string? digest, string hash) => string.IsNullOrWhiteSpace(digest) ||
        digest.Trim().Equals(hash, StringComparison.OrdinalIgnoreCase) ||
        digest.Trim().Equals("sha256:" + hash, StringComparison.OrdinalIgnoreCase);

    private async Task<Asset?> ResolveAsync(DownloadRequest request, CancellationToken token)
    {
        // 只接受原始 Release 资产地址，代理地址、分支归档和 latest 跳转均不可确定版本。
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "") return null;
        var parts = uri.AbsolutePath.Split('/');
        if (parts is not ["", var owner, var repo, "releases", "download", var escapedTag, var escapedName] ||
            !Regex.IsMatch(owner, @"\A[a-zA-Z0-9._-]{1,100}\z") || !Regex.IsMatch(repo, @"\A[a-zA-Z0-9._-]{1,100}\z")) return null;
        var tag = Uri.UnescapeDataString(escapedTag);
        var name = Uri.UnescapeDataString(escapedName);
        if (tag == "" || name == "" || request.ReleaseTag != null && request.ReleaseTag != tag ||
            request.AssetName != null && request.AssetName != name) return null;
        // 管理器更新必须有上游发布摘要，镜像自算摘要不作为发布者凭证。
        if (owner.Equals("RoyZ-iwnl", StringComparison.OrdinalIgnoreCase) && repo.Equals("GHPC-Mod-Manager", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(request.ExpectedDigest)) return null;

        foreach (var prerelease in request.PreRelease is bool selected ? new[] { selected } : new[] { false, true })
        {
            var channel = prerelease ? "prerelease" : "stable";
            Manifest release;
            try
            {
                release = await ReadAsync<Manifest>($"/v1/releases/{owner}/{repo}?channel={channel}", token, signed: false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { continue; }
            if (release.TagName != tag || release.Prerelease != prerelease) continue;
            if (!release.MirrorAvailable || release.Status != "ready") return null;
            var asset = release.Assets.SingleOrDefault(a => a.DownloadUrl == request.Url && a.Name == name);
            if (asset is not { Id: > 0, Required: true, MirrorState: "ready", Size: > 0 } || asset.Size > Array.MaxLength ||
                request.ExpectedSize > 0 && request.ExpectedSize != asset.Size || !IsHash(asset.MirrorSha256) ||
                !Matches(asset.Digest, asset.MirrorSha256) || !Matches(request.ExpectedDigest, asset.MirrorSha256)) return null;
            return asset;
        }
        return null;
    }

    public async Task<byte[]?> TryDownloadAsync(DownloadRequest request, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enabled) return null;
        if (Interlocked.Read(ref CurrentLimits.DownloadResume) > DateTimeOffset.UtcNow.UtcTicks &&
            request.Url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) && request.Url.Contains("/releases/download/"))
            throw new EdgeQuotaException(new DateTimeOffset(Interlocked.Read(ref CurrentLimits.DownloadResume), TimeSpan.Zero));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        void CheckEnabled(object? sender, PropertyChangedEventArgs args)
        {
            if (!Enabled) lifetime.Cancel();
        }
        online.PropertyChanged += CheckEnabled;
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var asset = await ResolveAsync(request, lifetime.Token).ConfigureAwait(false);
                if (asset == null) return null;
                var gate = _fileLocks[Convert.ToByte(asset.MirrorSha256[..2], 16) % _fileLocks.Length];
                await gate.WaitAsync(lifetime.Token).ConfigureAwait(false);
                try
                {
                    var data = await DownloadAsync(asset, progress, lifetime.Token).ConfigureAwait(false);
                    lifetime.Token.ThrowIfCancellationRequested();
                    return data;
                }
                catch (RebuildSessionException) when (attempt == 0) { /* 重新核对清单后仅补缺失块 */ }
                finally { gate.Release(); }
            }
        }
        catch (EdgeQuotaException) when (Enabled && !token.IsCancellationRequested) { throw; }
        catch (InvalidDataException) { log.LogWarning(Strings.EdgeIntegrityFailure); }
        catch (Exception) { /* 网络错误、停用或协议不可用，静默回原下载器 */ }
        finally { online.PropertyChanged -= CheckEnabled; }
        token.ThrowIfCancellationRequested();
        return null;
    }

    private async Task<byte[]> DownloadAsync(Asset asset, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        var resume = new DateTimeOffset(Interlocked.Read(ref CurrentLimits.DownloadResume), TimeSpan.Zero);
        if (resume > DateTimeOffset.UtcNow) throw new EdgeQuotaException(resume);
        var session = await ReadAsync<Session>("/v1/downloads", token, new { assetId = asset.Id }).ConfigureAwait(false);
        if (!Regex.IsMatch(session.SessionId, @"\A[A-Za-z0-9_-]{1,256}\z") || session.Sha256 != asset.MirrorSha256 ||
            session.AssetId != asset.Id || session.FileName != asset.Name || session.Size != asset.Size ||
            session.Chunks.Length == 0 || session.Chunks.Any(c => c.Size is <= 0 or > 8388608 || !IsHash(c.Sha256)) ||
            session.Chunks.Sum(c => (long)c.Size) != asset.Size) throw new InvalidDataException();
        Array.Sort(session.Chunks, (a, b) => a.Index.CompareTo(b.Index));
        if (session.Chunks.Where((c, i) => c.Index != i).Any()) throw new InvalidDataException();

        var directory = Directory.CreateDirectory(Path.Combine(settings.AppDataPath, "edge_chunks", session.Sha256)).FullName;
        string Block(Chunk c) => Path.Combine(directory, $"{c.Index}.chunk");
        var bytes = new long[session.Chunks.Length];
        var clock = Stopwatch.StartNew();
        long fromDisk = 0, lastReport = -100;
        void Report(Chunk chunk, long count, bool force = false)
        {
            lock (bytes)
            {
                bytes[chunk.Index] = count;
                if (progress == null || !force && clock.ElapsedMilliseconds - lastReport < 120) return;
                lastReport = clock.ElapsedMilliseconds;
                var total = bytes.Sum();
                long start = 0;
                var segments = session.Chunks.Select(c => new ChunkSegmentInfo
                {
                    StartByte = start, EndByte = (start += c.Size) - 1, BytesDownloaded = bytes[c.Index],
                    SegmentStatus = bytes[c.Index] == c.Size ? ChunkSegmentStatus.Completed :
                        bytes[c.Index] > 0 ? ChunkSegmentStatus.Downloading : ChunkSegmentStatus.Pending
                }).ToArray();
                progress.Report(new DownloadProgress
                {
                    BytesReceived = total, TotalBytes = asset.Size, ElapsedTime = clock.Elapsed,
                    SpeedBytesPerSecond = (total - fromDisk) / Math.Max(0.1, clock.Elapsed.TotalSeconds),
                    ProgressPercentage = Math.Min(99.9, total * 100d / asset.Size), ChunkSegments = segments
                });
            }
        }

        var missing = new List<Chunk>();
        foreach (var chunk in session.Chunks)
        {
            if (await VerifiedAsync(Block(chunk), chunk.Size, chunk.Sha256, token).ConfigureAwait(false))
            {
                bytes[chunk.Index] = chunk.Size;
                fromDisk += chunk.Size;
            }
            else missing.Add(chunk);
        }
        Report(session.Chunks[0], bytes[0], true);
        if (missing.Count > 0)
        {
            var quota = await ReadAsync<Quota>("/v1/quota", token).ConfigureAwait(false);
            if (quota.RetryAfterSeconds > 0) throw WaitForQuota(DateTimeOffset.UtcNow.AddSeconds(quota.RetryAfterSeconds));
            await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token },
                async (chunk, ct) =>
                {
                    await FetchAsync(session, chunk, Block(chunk), count => Report(chunk, count), ct);
                    Report(chunk, chunk.Size, true);
                }).ConfigureAwait(false);
        }

        // 仅使用摘要与块序号构造路径，不将远端文件名拼入本地路径。
        var temp = Path.Combine(directory, "merged.tmp");
        var final = Path.Combine(directory, "verified.bin");
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                foreach (var chunk in session.Chunks)
                {
                    await using var input = File.OpenRead(Block(chunk));
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                }
            }
            if (!await VerifiedAsync(temp, asset.Size, session.Sha256, token).ConfigureAwait(false)) throw new InvalidDataException();
            File.Move(temp, final, overwrite: true);
            var data = await File.ReadAllBytesAsync(final, token).ConfigureAwait(false);
            foreach (var chunk in session.Chunks) File.Delete(Block(chunk));
            return data;
        }
        finally
        {
            File.Delete(temp);
            File.Delete(final);
        }
    }

    private static async Task<bool> VerifiedAsync(string path, long size, string hash, CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        await using var input = File.OpenRead(path);
        return input.Length == size && Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false))
            .Equals(hash, StringComparison.OrdinalIgnoreCase);
    }

    private async Task FetchAsync(Session session, Chunk chunk, string path, Action<long> report, CancellationToken token)
    {
        var temp = path + ".tmp";
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var ticket = await ReadAsync<Ticket>($"/v1/downloads/{session.SessionId}/grants", token, new { chunkIndex = chunk.Index });
                if (ticket.SessionId != session.SessionId || ticket.ChunkIndex != chunk.Index || string.IsNullOrWhiteSpace(ticket.Grant))
                    throw new InvalidDataException();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await online.SendAsync(HttpMethod.Get, $"/dl/{session.Sha256}/{chunk.Index}",
                    signed: false, grant: ticket.Grant, cancellationToken: timeout.Token);
                await CheckDownloadResponseAsync(response, timeout.Token);
                if (response.Content.Headers.ContentLength is long length && length != chunk.Size ||
                    !response.Headers.TryGetValues("X-Chunk-Sha256", out var hashes) || !hashes.SequenceEqual(new[] { chunk.Sha256 }))
                    throw new InvalidDataException();
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    int read, total = 0;
                    while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        total += read;
                        if (total > chunk.Size) throw new InvalidDataException();
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                        if (total < chunk.Size) report(total);
                    }
                    if (total != chunk.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(chunk.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                }
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 2 && ex is RefreshGrantException or InvalidDataException or HttpIOException)
            {
                report(0); // 必须重新申请一次性票据
            }
            finally { File.Delete(temp); }
        }
    }
}
