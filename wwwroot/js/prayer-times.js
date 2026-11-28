// Live clock and next-prayer highlight. All times are Malaysia time (UTC+8),
// whatever time zone the visitor's device is set to.
(function () {
    'use strict';

    var PRAYERS = ['fajr', 'dhuhr', 'asr', 'maghrib', 'isha']; // syuruk is never "next"
    var DAY_MS = 86400000;

    function pad(n) { return String(n).padStart(2, '0'); }

    function setText(el, value) {
        if (el && el.textContent !== value) el.textContent = value;
    }

    function addMinutes(time, minutes) {
        var p = time.split(':');
        var total = (Number(p[0]) * 60 + Number(p[1]) + minutes) % 1440;
        return pad(Math.floor(total / 60)) + ':' + pad(total % 60);
    }

    // Reload to fetch new dates, at most once every 10 minutes.
    function reloadForNewData() {
        try {
            var last = Number(sessionStorage.getItem('prayerReload')) || 0;
            if (Date.now() - last < 600000) return;
            sessionStorage.setItem('prayerReload', String(Date.now()));
        } catch (e) {
            return; // without storage a reload loop cannot be ruled out
        }
        window.location.reload();
    }

    function init(root) {
        var config = JSON.parse(root.getAttribute('data-config'));
        var text = config.text;
        var cards = root.querySelectorAll('[data-prayer]');

        function findDay(date) {
            return config.days.find(function (d) { return d.date === date; });
        }

        function tick() {
            // Shift by 8 hours, then read the UTC fields as Malaysia local time.
            var now = new Date(Date.now() + 8 * 3600000);
            var date = now.toISOString().slice(0, 10);
            var time = now.toISOString().slice(11, 16);
            var hour = now.getUTCHours();

            setText(root.querySelector('[data-clock] span'),
                pad(hour % 12 || 12) + ':' + pad(now.getUTCMinutes()) + ':' + pad(now.getUTCSeconds()) +
                ' ' + (hour < 12 ? text.am : text.pm));
            setText(root.querySelector('[data-gregorian]'),
                text.weekdays[now.getUTCDay()] + ', ' + now.getUTCDate() + ' ' +
                text.months[now.getUTCMonth()] + ' ' + now.getUTCFullYear());

            var today = findDay(date);
            if (!today) {
                // Never show an old date's times as today's.
                cards.forEach(function (card) {
                    card.classList.remove('is-next');
                    setText(card.querySelector('[data-time]'), '--:--');
                    setText(card.querySelector('[data-iqamah]'), '-');
                    setText(card.querySelector('[data-tag]'), '');
                });
                setText(root.querySelector('[data-hijri]'), '');
                reloadForNewData();
                return;
            }

            var h = today.hijri.split('-');
            var month = text.hijriMonths[Number(h[1]) - 1];
            setText(root.querySelector('[data-hijri]'),
                month ? Number(h[2]) + ' ' + month + ' ' + h[0] : today.hijri);

            var tomorrow = findDay(new Date(now.getTime() + DAY_MS).toISOString().slice(0, 10));
            var next = PRAYERS.find(function (key) { return today[key] > time; });
            var nextIsTomorrow = !next && !!tomorrow;
            if (nextIsTomorrow) next = 'fajr';

            cards.forEach(function (card) {
                var key = card.getAttribute('data-prayer');
                var isNext = key === next;
                var azan = (isNext && nextIsTomorrow ? tomorrow : today)[key];
                var offset = config.iqamah[key];

                card.classList.toggle('is-next', isNext);
                if (isNext) card.setAttribute('aria-current', 'time');
                else card.removeAttribute('aria-current');

                setText(card.querySelector('[data-time]'), azan);
                setText(card.querySelector('[data-iqamah]'),
                    offset === undefined ? '-' : addMinutes(azan, offset));
                setText(card.querySelector('[data-tag]'),
                    isNext ? (nextIsTomorrow ? text.tomorrow : text.next) : '');
            });
        }

        tick();
        window.setInterval(tick, 1000);
        document.addEventListener('visibilitychange', function () {
            if (!document.hidden) tick();
        });
    }

    document.querySelectorAll('[data-prayer-times]').forEach(init);
}());
