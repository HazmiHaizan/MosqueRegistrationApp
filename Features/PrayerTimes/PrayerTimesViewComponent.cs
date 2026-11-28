#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MosqueRegistrationApp.PrayerTimes;

public sealed class PrayerTimesViewComponent : ViewComponent
{
    private readonly PrayerTimesService _service;
    private readonly PrayerTimesOptions _options;

    public PrayerTimesViewComponent(PrayerTimesService service, IOptions<PrayerTimesOptions> options)
    {
        _service = service;
        _options = options.Value;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var days = await _service.GetUpcomingAsync(_options.Zone, HttpContext.RequestAborted);
        var english = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        return View(PrayerTimesViewModel.Create(days, _options, english, PrayerTimesService.MalaysiaNow));
    }
}

public sealed record PrayerCard(string Key, string Name, string Icon, string Time, string Iqamah, bool IsNext, string Tag);

public sealed class PrayerTimesViewModel
{
    private static readonly (string Key, string Icon)[] Slots =
    {
        ("fajr", "bi-sunrise"), ("syuruk", "bi-brightness-alt-high"), ("dhuhr", "bi-sun"),
        ("asr", "bi-brightness-high"), ("maghrib", "bi-sunset"), ("isha", "bi-moon-stars")
    };

    // Syuruk marks sunrise, not a prayer, so it is never "next".
    private static readonly string[] Prayers = { "fajr", "dhuhr", "asr", "maghrib", "isha" };

    public bool IsAvailable { get; private set; }
    public PrayerText Text { get; private set; } = PrayerText.Malay;
    public IReadOnlyList<PrayerCard> Cards { get; private set; } = Array.Empty<PrayerCard>();
    public string Zone { get; private set; } = "";
    public string ZoneName { get; private set; } = "";
    public string Clock { get; private set; } = "";
    public string HijriDate { get; private set; } = "";
    public string GregorianDate { get; private set; } = "";
    public string ClientJson { get; private set; } = "";

    public static PrayerTimesViewModel Create(
        IReadOnlyList<PrayerDay> days, PrayerTimesOptions options, bool english, DateTime now)
    {
        var text = english ? PrayerText.English : PrayerText.Malay;
        var model = new PrayerTimesViewModel { Text = text, Zone = options.Zone, ZoneName = options.ZoneName };

        var today = days.FirstOrDefault(d => d.Date == PrayerTimesService.IsoDate(now));
        if (today == null) return model;

        var tomorrow = days.FirstOrDefault(d => d.Date == PrayerTimesService.IsoDate(now.AddDays(1)));
        var time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        var next = Prayers.FirstOrDefault(k => string.CompareOrdinal(today.TimeOf(k), time) > 0);
        var nextIsTomorrow = next == null && tomorrow != null;
        if (nextIsTomorrow) next = "fajr";

        var iqamah = Prayers
            .Where(k => options.IqamahMinutes.ContainsKey(k))
            .ToDictionary(k => k, k => options.IqamahMinutes[k]);

        model.IsAvailable = true;
        model.Cards = Slots.Select(slot =>
        {
            var isNext = slot.Key == next;
            var day = isNext && nextIsTomorrow ? tomorrow! : today;
            var azan = day.TimeOf(slot.Key);
            return new PrayerCard(
                slot.Key, text.Names[slot.Key], slot.Icon, azan,
                iqamah.TryGetValue(slot.Key, out var minutes) ? AddMinutes(azan, minutes) : "-",
                isNext,
                isNext ? (nextIsTomorrow ? text.Tomorrow : text.Next) : "");
        }).ToList();

        var suffix = now.Hour < 12 ? text.Am : text.Pm;
        model.Clock = now.ToString("hh:mm:ss", CultureInfo.InvariantCulture) + " " + suffix;
        model.GregorianDate =
            $"{text.Weekdays[(int)now.DayOfWeek]}, {now.Day} {text.Months[now.Month - 1]} {now.Year}";
        model.HijriDate = FormatHijri(today.Hijri, text);
        model.ClientJson = JsonSerializer.Serialize(
            new { days, iqamah, text }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return model;
    }

    private static string AddMinutes(string time, int minutes) =>
        TimeSpan.ParseExact(time, @"hh\:mm", CultureInfo.InvariantCulture)
            .Add(TimeSpan.FromMinutes(minutes))
            .ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    // "1448-06-17" -> "17 Jamadilakhir 1448"
    // Handles both "1448-06-17" (yyyy-MM-dd) and "17-06-1448" (dd-MM-yyyy)
    private static string FormatHijri(string hijri, PrayerText text)
    {
        var p = hijri.Split(new[] { '-', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (p.Length != 3 || !int.TryParse(p[1], out var m) || m is < 1 or > 12)
            return hijri;

        // If first segment is 4 digits, format is yyyy-MM-dd; otherwise dd-MM-yyyy
        if (p[0].Length == 4 && int.TryParse(p[2], out var d1))
            return $"{d1} {text.HijriMonths[m - 1]} {p[0]}";

        if (p[2].Length == 4 && int.TryParse(p[0], out var d2))
            return $"{d2} {text.HijriMonths[m - 1]} {p[2]}";

        return hijri;
    }
}

public sealed record PrayerText(
    string Title, string Zone, string Iqamah, string Next, string Tomorrow,
    string Source, string Unavailable, string OpenSource, string Am, string Pm,
    string[] Weekdays, string[] Months, string[] HijriMonths,
    Dictionary<string, string> Names)
{
    public static readonly PrayerText Malay = new(
        "Waktu Solat", "Zon", "Iqamah", "Seterusnya", "Esok",
        "Sumber: e-Solat JAKIM", "Waktu solat tidak dapat dipaparkan buat masa ini.",
        "Semak di e-Solat JAKIM", "PG", "PTG",
        new[] { "Ahad", "Isnin", "Selasa", "Rabu", "Khamis", "Jumaat", "Sabtu" },
        new[] { "Januari", "Februari", "Mac", "April", "Mei", "Jun", "Julai", "Ogos", "September", "Oktober", "November", "Disember" },
        new[] { "Muharam", "Safar", "Rabiulawal", "Rabiulakhir", "Jamadilawal", "Jamadilakhir", "Rejab", "Syaaban", "Ramadan", "Syawal", "Zulkaedah", "Zulhijah" },
        new Dictionary<string, string>
        {
            ["fajr"] = "Subuh", ["syuruk"] = "Syuruk", ["dhuhr"] = "Zohor",
            ["asr"] = "Asar", ["maghrib"] = "Maghrib", ["isha"] = "Isyak"
        });

    public static readonly PrayerText English = new(
        "Prayer Times", "Zone", "Iqamah", "Next", "Tomorrow",
        "Source: e-Solat JAKIM", "Prayer times are unavailable right now.",
        "Check e-Solat JAKIM", "AM", "PM",
        new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" },
        new[] { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" },
        new[] { "Muharram", "Safar", "Rabiulawal", "Rabiulakhir", "Jamadilawal", "Jamadilakhir", "Rajab", "Shaban", "Ramadan", "Shawwal", "Zulqadah", "Zulhijjah" },
        new Dictionary<string, string>
        {
            ["fajr"] = "Fajr", ["syuruk"] = "Sunrise", ["dhuhr"] = "Dhuhr",
            ["asr"] = "Asr", ["maghrib"] = "Maghrib", ["isha"] = "Isha"
        });
}