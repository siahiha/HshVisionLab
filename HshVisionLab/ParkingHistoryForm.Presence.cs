using System.Globalization;
using static HshVisionLab.ParkingForm;

namespace HshVisionLab;

internal sealed partial class ParkingHistoryForm
{
    private readonly HashSet<string> _expandedSpots = new(StringComparer.Ordinal);
    private sealed class SpotGroup(ParkingPresenceGroup spot, long through, DateTimeOffset from, DateTimeOffset until, ParkingPresenceMerge merge)
    {
        internal ParkingPresenceGroup Spot { get; } = spot;
        internal long Through { get; } = through;
        internal DateTimeOffset From { get; } = from;
        internal DateTimeOffset Until { get; } = until;
        internal ParkingPresenceMerge Merge { get; } = merge;
        internal bool Expanded { get; set; }
        internal int Generation { get; set; }
    }

    private static string Duration(long ms) => $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}";

    private async Task DisplayPresenceAsync(ParkingPresenceGroupPage report, DateTimeOffset from, DateTimeOffset until, ParkingPresenceMerge merge)
    {
        _periods.Rows.Clear();
        var expandedRows = new List<DataGridViewRow>();
        foreach (var spot in report.Items)
        {
            var row = _periods.Rows[_periods.Rows.Add("", "", "", L("Total", "جمع") + " · " + Duration(spot.TotalMs))];
            var group = new SpotGroup(spot, report.Through, from, until, merge) { Expanded = _expandedSpots.Contains(spot.SpotId) };
            row.Tag = group;
            row.Cells[0] = ActionCell((group.Expanded ? "− " : "+ ") + spot.SpotName);
            row.DefaultCellStyle.BackColor = SystemColors.ControlLight;
            if (group.Expanded) expandedRows.Add(row);
        }
        var total = _periods.Rows[_periods.Rows.Add(L("Total time present", "جمع کل حضور"), "", "", Duration(report.TotalMs))];
        total.DefaultCellStyle.BackColor = SystemColors.ControlDark;
        foreach (var row in expandedRows)
        {
            if (IsDisposed || Disposing || _reloadDates) return;
            await LoadSpotDetailsAsync(row, (SpotGroup)row.Tag!, 0);
        }
    }

    private static DataGridViewButtonCell ActionCell(string title, long? offset = null) =>
        new() { Value = title, FlatStyle = FlatStyle.Flat, Tag = offset };

    private async void PresenceCellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _readingPage) return;
        var row = _periods.Rows[e.RowIndex];
        if (row.Cells[e.ColumnIndex] is not DataGridViewButtonCell button) return;
        if (row.Tag is SpotGroup group)
        {
            group.Expanded = !group.Expanded;
            group.Generation++;
            row.Cells[0].Value = (group.Expanded ? "− " : "+ ") + group.Spot.SpotName;
            if (group.Expanded)
            {
                _expandedSpots.Add(group.Spot.SpotId);
                await LoadSpotDetailsAsync(row, group, 0);
            }
            else
            {
                _expandedSpots.Remove(group.Spot.SpotId);
                RemoveDetails(row);
            }
        }
        else if (row.Tag is DataGridViewRow parent && parent.Tag is SpotGroup owner && button.Tag is long offset)
            await LoadSpotDetailsAsync(parent, owner, offset);
    }

    private void RemoveDetails(DataGridViewRow parent)
    {
        int next = parent.Index + 1;
        while (next < _periods.Rows.Count && ReferenceEquals(_periods.Rows[next].Tag, parent))
            _periods.Rows.RemoveAt(next);
    }

    private async Task LoadSpotDetailsAsync(DataGridViewRow parent, SpotGroup group, long offset)
    {
        int generation = ++group.Generation;
        RemoveDetails(parent);
        int index = parent.Index + 1;
        DataGridViewRow Insert(string first = "", string arrival = "", string departure = "", string duration = "")
        {
            _periods.Rows.Insert(index, first, arrival, departure, duration);
            var row = _periods.Rows[index++];
            row.Tag = parent;
            row.Cells[0].Style.Padding = new Padding(24, 0, 0, 0);
            return row;
        }

        Insert(L("Loading…", "در حال دریافت…"));
        bool IsCurrent() => !IsDisposed && !Disposing && parent.DataGridView == _periods &&
            Presence && group.Expanded && group.Generation == generation;
        ParkingPresencePage page;
        try
        {
            page = await Task.Run(() => _store.ReadPresence(_cameraId, offset, group.Through,
                fromUtc: group.From, untilUtc: group.Until, spotId: group.Spot.SpotId, merge: group.Merge));
        }
        catch (Exception)
        {
            if (!IsCurrent()) return;
            RemoveDetails(parent);
            index = parent.Index + 1;
            var retry = Insert(L("Could not load details.", "جزئیات دریافت نشد."));
            retry.Cells[1] = ActionCell(L("Retry", "تلاش دوباره"), offset);
            return;
        }
        if (!IsCurrent()) return;
        RemoveDetails(parent);
        index = parent.Index + 1;
        var culture = CultureInfo.GetCultureInfo(UiLocalization.IsPersian ? "fa-IR" : "en-US");
        foreach (var period in page.Items)
            Insert(period.TargetType == ParkingTarget.Person ? L("Person", "انسان") : L("Vehicle", "خودرو"),
                period.ArrivalUtc?.ToLocalTime().ToString("G", culture) ?? L("Arrival unrecorded", "ورود ثبت نشده"),
                period.DepartureUtc?.ToLocalTime().ToString("G", culture) ?? L("Departure unrecorded", "خروج ثبت نشده"),
                period.DurationMs.HasValue ? Duration(period.DurationMs.Value) : "—");
        if (offset > 0 || page.NextOffset.HasValue)
        {
            var pager = Insert();
            if (offset > 0) pager.Cells[0] = ActionCell(L("Previous details", "جزئیات قبلی"), Math.Max(0, offset - 50));
            if (page.NextOffset is long next) pager.Cells[1] = ActionCell(L("Next details", "جزئیات بعدی"), next);
        }
    }
}
