using CommunityToolkit.Mvvm.ComponentModel;
using GHPC_Mod_Manager.Models;
using GHPC_Mod_Manager.Resources;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GHPC_Mod_Manager.Services;

/// <summary>在 UI 线程按目录 ID 共享评分；身份变更时通知视图重新绑定。</summary>
public interface IModRatingService : INotifyPropertyChanged
{
    int Session { get; }
    ModRating? Observe(ModViewModel? mod);
    Task SubmitAsync(ModViewModel mod, ModRating rating, decimal score);
}

/// <summary>卡片与详情共享的当前设备评分状态。</summary>
public sealed partial class ModRating(string id) : ObservableObject
{
    internal string Id { get; } = id;
    internal DateTimeOffset FreshUntil;
    internal bool Reading;
    internal int Revision;
    internal bool HasSummary;
    [ObservableProperty] private decimal? average;
    [ObservableProperty] private string summary = Strings.RatingLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSubmit))] private decimal? selection;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSelect), nameof(CanSubmit))] private bool busy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSelect), nameof(CanSubmit), nameof(Message))] private bool voted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSelect), nameof(CanSubmit), nameof(Message))] private string? restriction;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSelect), nameof(CanSubmit), nameof(Message))] private string? blocked;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Message))] private string? error;
    public string? Message => Voted ? Strings.RatingVoted : Blocked ?? Restriction ?? Error;
    public bool CanSelect => !Voted && !Busy && Restriction == null && Blocked == null;
    public bool CanSubmit => CanSelect;
    public decimal SubmissionScore => Selection ?? 0m;
}

/// <summary>只读汇总和一次性设备投票，独立于下载与镜像。</summary>
public sealed class ModRatingService : ObservableObject, IModRatingService
{
    private readonly IOnlineService _online;
    private readonly ILoggingService _log;
    private readonly string _directory;
    private readonly SemaphoreSlim _reads = new(4), _storage = new(1);
    private readonly Dictionary<string, ModRating> _ratings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _limits = new();
    private readonly HashSet<string> _disabled = new();
    private Task<HashSet<string>>? _votes;
    private string? _device;
    public int Session { get; private set; }

    public ModRatingService(IOnlineService online, ILoggingService log)
        : this(online, log, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GHPC", "Mirror", "ratings")) { }

    internal ModRatingService(IOnlineService online, ILoggingService log, string directory)
    {
        _online = online;
        _log = log;
        _directory = directory;
        online.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IOnlineService.IsReady) or nameof(IOnlineService.DeviceId) or null or "")
                ChangeDevice();
        };
        ChangeDevice();
    }

    private void ChangeDevice()
    {
        var device = _online.IsReady ? _online.DeviceId : null;
        if (_device == device) return;
        _device = device;
        if (device != null) _disabled.Remove(device);
        _votes = null;
        _ratings.Clear();
        Session++;
        OnPropertyChanged(nameof(Session));
    }

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 100 } and not "." and not ".."
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static bool Eligible(ModViewModel? mod) => mod is { IsUnsupportedManualMod: false, IsDelisted: false }
        && ValidId(mod.Id) && string.Equals(mod.Id, mod.Config?.Id, StringComparison.OrdinalIgnoreCase);

    public ModRating? Observe(ModViewModel? mod)
    {
        if (_device == null || !Eligible(mod)) return null;
        var id = mod!.Id;
        if (!_ratings.TryGetValue(id, out var state))
        {
            state = new ModRating(id) { Blocked = DeviceRestriction(_device) };
            _ratings.Add(id, state);
            _votes ??= ReadVotesAsync(_device);
            _ = ApplyVoteAsync(state, _votes);
        }
        if (!state.Reading && !state.Busy && state.FreshUntil <= DateTimeOffset.UtcNow)
            _ = ReadSummaryAsync(state, Session);
        return state;
    }

    private static async Task ApplyVoteAsync(ModRating state, Task<HashSet<string>> votes)
    {
        if ((await votes).Contains(state.Id)) state.Voted = true;
    }

    private sealed record Result(
        [property: JsonPropertyName("averageScore")] decimal? Average,
        [property: JsonPropertyName("count")] long? Count,
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("modId")] string? Id,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("retryAfterSeconds")] int? Retry);

    private static void ApplySummary(ModRating state, Result? result, bool vote)
    {
        if (result == null || (vote ? !result.Ok : !string.Equals(result.Id, state.Id, StringComparison.OrdinalIgnoreCase))
            || !(result is { Count: > 0, Average: >= 0 and <= 5 } || (!vote && result is { Count: 0, Average: null })))
            throw new InvalidDataException();
        state.Summary = result.Count == 0 ? Strings.RatingNone : string.Format(Strings.RatingSummary, result.Average, result.Count);
        state.Average = result.Average;
        state.HasSummary = true;
        state.FreshUntil = DateTimeOffset.UtcNow.AddSeconds(30);
        state.Restriction = null;
    }

    private async Task ReadSummaryAsync(ModRating state, int session)
    {
        state.Reading = true;
        int revision = state.Revision;
        bool Current() => session == Session && revision == state.Revision;
        await _reads.WaitAsync();
        try
        {
            if (!Current() || state.Busy) return;
            using var response = await _online.SendAsync(HttpMethod.Get, $"/v1/ratings/{state.Id}/summary", signed: false);
            var json = await response.Content.ReadAsStringAsync();
            if (!Current()) return;
            if ((int)response.StatusCode is 404 or 503)
            {
                state.Restriction = (int)response.StatusCode == 404 ? Strings.RatingMissing : Strings.RatingUnavailable;
                state.Summary = state.Restriction;
                state.Average = null;
                state.HasSummary = false;
                return;
            }
            response.EnsureSuccessStatusCode();
            ApplySummary(state, JsonSerializer.Deserialize<Result>(json), false);
        }
        catch (Exception)
        {
            if (Current())
            {
                if (!state.HasSummary) state.Summary = Strings.RatingUnavailable;
                _log.LogWarning(nameof(Strings.RatingUnavailable));
            }
        }
        finally
        {
            state.Reading = false;
            _reads.Release();
        }
    }

    public async Task SubmitAsync(ModViewModel mod, ModRating rating, decimal score)
    {
        var device = _device;
        int session = Session;
        bool Valid() => session == Session && _online.IsReady && _online.DeviceId == device && mod.IsInstalled
            && Eligible(mod) && _ratings.GetValueOrDefault(mod.Id) == rating && !rating.Voted
            && rating.Restriction == null && rating.SubmissionScore == score;
        if (device == null || _votes == null || rating.Busy || score is < 0 or > 5 || score % 0.5m != 0 || !Valid()) return;
        rating.Busy = true;
        rating.Error = null;
        try
        {
            var votes = await _votes;
            if (!Valid() || DeviceRestriction(device) != null) return;
            if (votes.Contains(mod.Id)) { rating.Voted = true; return; }
            using var response = await _online.SendAsync(HttpMethod.Post, $"/v1/ratings/{rating.Id}", new { score });
            var status = (int)response.StatusCode;
            var json = await response.Content.ReadAsStringAsync();
            Result? result = null;
            try { result = JsonSerializer.Deserialize<Result>(json); }
            catch (JsonException) { _log.LogWarning(nameof(Strings.RatingUnavailable)); }
            if (status == 200 || (status == 409 && result?.Error == "ALREADY_RATED"))
            {
                if (status == 200)
                {
                    ApplySummary(rating, result, true);
                    // 成功响应包含本票，丢弃此前发起的汇总。
                    rating.Revision++;
                }
                rating.Voted = true;
                rating.Selection = null;
                votes.Add(rating.Id);
                await SaveVoteAsync(device, rating.Id);
                return;
            }
            switch (status)
            {
                case 400: rating.Error = Strings.RatingInvalid; break;
                case 401: rating.Error = Strings.RatingAuth; break;
                case 403:
                    _disabled.Add(device);
                    UpdateRestrictions(device);
                    break;
                case 404:
                case 503:
                    rating.Revision++;
                    rating.Restriction = status == 404 ? Strings.RatingMissing : Strings.RatingUnavailable;
                    rating.FreshUntil = default;
                    break;
                case 429:
                    var delay = result?.Retry is > 0 ? TimeSpan.FromSeconds(result.Retry.Value)
                        : response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
                    var until = DateTimeOffset.UtcNow.Add(delay);
                    if (until > _limits.GetValueOrDefault(device))
                    {
                        _limits[device] = until;
                        UpdateRestrictions(device);
                        _ = ExpireLimitAsync(device, until);
                    }
                    break;
                default: rating.Error = Strings.RatingUnknown; break;
            }
        }
        catch (Exception)
        {
            rating.Error = Strings.RatingUnknown;
            if (session == Session) _log.LogWarning(nameof(Strings.RatingUnknown));
        }
        finally { rating.Busy = false; }
    }

    private string? DeviceRestriction(string device) => _disabled.Contains(device) ? Strings.RatingDeviceDisabled
        : _limits.TryGetValue(device, out var until) && until > DateTimeOffset.UtcNow
            ? string.Format(Strings.RatingLimited, until.LocalDateTime) : null;

    private void UpdateRestrictions(string device)
    {
        if (device != _device) return;
        foreach (var state in _ratings.Values) state.Blocked = DeviceRestriction(device);
    }

    private async Task ExpireLimitAsync(string device, DateTimeOffset until)
    {
        while (_limits.GetValueOrDefault(device) == until)
        {
            var remaining = until - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) break;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 10, 3600000)));
        }
        UpdateRestrictions(device);
    }

    // 文件仅记录已投的目录 ID，不保存分值或设备明文。
    private string VotePath(string device) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device))) + ".txt");

    private async Task<HashSet<string>> ReadVotesAsync(string device)
    {
        await _storage.WaitAsync();
        try
        {
            var path = VotePath(device);
            if (File.Exists(path)) return new HashSet<string>((await File.ReadAllLinesAsync(path)).Where(ValidId), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception) { _log.LogWarning(nameof(Strings.RatingStorageError)); }
        finally { _storage.Release(); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private async Task SaveVoteAsync(string device, string id)
    {
        await _storage.WaitAsync();
        try
        {
            Directory.CreateDirectory(_directory);
            await File.AppendAllTextAsync(VotePath(device), id + "\n");
        }
        catch (Exception) { _log.LogWarning(nameof(Strings.RatingStorageError)); }
        finally { _storage.Release(); }
    }
}
