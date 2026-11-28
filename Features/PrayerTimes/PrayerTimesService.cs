#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MosqueRegistrationApp.PrayerTimes;

/// <summary>Bound to the "PrayerTimes" section of appsettings.json.</summary>
public sealed class PrayerTimesOptions
{
    public string Zone { get; set; } = "SGR01";
    public string ZoneName { get; set; } = "Selangor";

    /// <summary>
    /// Minutes between azan and iqamah, set by the mosque (e-Solat does not provide it).
    /// Keys: fajr, dhuhr, asr, maghrib, isha. A missing key shows "-".
    /// </summary>
    public Dictionary<string, int> IqamahMinutes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One day of times. Date is yyyy-MM-dd, times are HH:mm (Malaysia time).</summary>
public sealed record PrayerDay(
    string Date, string Hijri,
    string Fajr, string Syuruk, string Dhuhr, string Asr, string Maghrib, string Isha)
{
    public string TimeOf(string key) => key switch
    {
        "fajr" => Fajr,
        "syuruk" => Syuruk,
        "dhuhr" => Dhuhr,
        "asr" => Asr,
        "maghrib" => Maghrib,
        "isha" => Isha,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };
}

public sealed class PrayerTimesService
{
    private const int DaysAhead = 6;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly ILogger<PrayerTimesService> _logger;

    public PrayerTimesService(HttpClient http, IMemoryCache cache, ILogger<PrayerTimesService> logger)
    {
        _http = http;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>Malaysia is UTC+8 all year, so no time zone database is needed.</summary>
    public static DateTime MalaysiaNow => DateTime.UtcNow.AddHours(8);

    public static string IsoDate(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Today and the following days. Returns an empty list if e-Solat is unreachable
    /// and nothing usable is cached. Does not throw for e-Solat failures.
    /// </summary>
    public async Task<IReadOnlyList<PrayerDay>> GetUpcomingAsync(string zone, CancellationToken ct)
    {
        var today = MalaysiaNow.Date;
        var freshKey = $"prayer:{zone}:{IsoDate(today)}";
        var lastGoodKey = $"prayer:{zone}:last";
        var failedKey = $"prayer:{zone}:failed";

        if (_cache.TryGetValue(freshKey, out IReadOnlyList<PrayerDay>? cached) && cached != null)
            return cached;

        if (_cache.TryGetValue(failedKey, out _))
            return LastGood(lastGoodKey, today);

        await Gate.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(freshKey, out cached) && cached != null)
                return cached;
            if (_cache.TryGetValue(failedKey, out _))
                return LastGood(lastGoodKey, today);

            var days = await FetchAsync(zone, today, today.AddDays(DaysAhead), ct);
            if (days.All(d => d.Date != IsoDate(today)))
                throw new InvalidDataException($"e-Solat response does not include today ({IsoDate(today)}).");

            _cache.Set(freshKey, days, TimeSpan.FromHours(6));
            _cache.Set(lastGoodKey, days, TimeSpan.FromDays(DaysAhead + 1));
            return days;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not load prayer times for zone {Zone}.", zone);
            _cache.Set(failedKey, true, TimeSpan.FromMinutes(2));
            return LastGood(lastGoodKey, today);
        }
        finally
        {
            Gate.Release();
        }
    }

    private IReadOnlyList<PrayerDay> LastGood(string key, DateTime today) =>
        _cache.TryGetValue(key, out IReadOnlyList<PrayerDay>? days) && days != null
        && days.Any(d => d.Date == IsoDate(today))
            ? days
            : Array.Empty<PrayerDay>();

    private async Task<IReadOnlyList<PrayerDay>> FetchAsync(
        string zone, DateTime from, DateTime to, CancellationToken ct)
    {
        var url = "index.php?r=esolatApi/takwimsolat&period=duration&zone=" + Uri.EscapeDataString(zone);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["datestart"] = IsoDate(from),
            ["dateend"] = IsoDate(to)
        });

        using var response = await _http.PostAsync(url, form, ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public static IReadOnlyList<PrayerDay> Parse(string json)
    {
        var result = JsonSerializer.Deserialize<ApiResponse>(json, JsonOptions);
        if (result?.PrayerTime == null || result.Status?.StartsWith("OK", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidDataException($"Unexpected e-Solat status: {result?.Status ?? "none"}");

        return result.PrayerTime
            .Select(d => new PrayerDay(
                ParseDate(d.Date), (d.Hijri ?? "").Trim(),
                ParseTime(d.Fajr), ParseTime(d.Syuruk), ParseTime(d.Dhuhr),
                ParseTime(d.Asr), ParseTime(d.Maghrib), ParseTime(d.Isha)))
            .OrderBy(d => d.Date, StringComparer.Ordinal)
            .ToList();
    }

    // Handles "27-Nov-2026", "27-11-2026", "2026-11-27", and "/" separators (English & Malay months).
    private static string ParseDate(string? value)
    {
        var trimmed = (value ?? "").Trim();
        if (DateTime.TryParseExact(trimmed, new[] { "yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy", "yyyy/MM/dd" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoParsed))
        {
            return IsoDate(isoParsed);
        }

        var parts = trimmed.Split(new[] { '-', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || parts[1].Length < 3)
            throw new FormatException($"Unexpected date: {value}");

        var month = parts[1].Substring(0, 3).ToLowerInvariant() switch
        {
            "jan" => 1, "feb" => 2, "mar" or "mac" => 3, "apr" => 4,
            "may" or "mei" => 5, "jun" => 6, "jul" => 7, "aug" or "ogo" => 8,
            "sep" => 9, "oct" or "okt" => 10, "nov" => 11, "dec" or "dis" => 12,
            _ => throw new FormatException($"Unexpected month: {value}")
        };

        return IsoDate(new DateTime(
            int.Parse(parts[2], CultureInfo.InvariantCulture), month,
            int.Parse(parts[0], CultureInfo.InvariantCulture)));
    }

    // Handles "05:51:00", "5:51:00", "05:51", and "5:51"
    private static string ParseTime(string? value)
    {
        var trimmed = (value ?? "").Trim();
        if (TimeSpan.TryParseExact(trimmed, new[] { @"hh\:mm\:ss", @"h\:mm\:ss", @"hh\:mm", @"h\:mm" },
            CultureInfo.InvariantCulture, out var ts))
        {
            return ts.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }

        throw new FormatException($"Unexpected time: {value}");
    }

    private sealed class ApiResponse
    {
        public List<ApiDay>? PrayerTime { get; set; }
        public string? Status { get; set; }
    }

    private sealed class ApiDay
    {
        public string? Hijri { get; set; }
        public string? Date { get; set; }
        public string? Fajr { get; set; }
        public string? Syuruk { get; set; }
        public string? Dhuhr { get; set; }
        public string? Asr { get; set; }
        public string? Maghrib { get; set; }
        public string? Isha { get; set; }
    }
}

public static class PrayerTimesRegistration
{
    public static IServiceCollection AddPrayerTimes(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.Configure<PrayerTimesOptions>(configuration.GetSection("PrayerTimes"));
        services.AddHttpClient<PrayerTimesService>(client =>
        {
            client.BaseAddress = new Uri("https://www.e-solat.gov.my/");
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MAES24-Portal/1.0");
        });
        return services;
    }
}