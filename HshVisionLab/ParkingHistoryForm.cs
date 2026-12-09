using System.Globalization;
using Telerik.WinControls.UI;
using static HshVisionLab.ParkingForm;

namespace HshVisionLab;

internal sealed partial class ParkingHistoryForm : Form
{
    private readonly ParkingHistoryStore _store;
    private readonly string _cameraId;
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ForeColor = SystemColors.ControlText
    };
    private readonly PictureBox _photo = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label _caption = new() { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _status = new() { AutoSize = true, Padding = new Padding(6) };
    private readonly Button _latest, _older, _previous;
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 165 };
    private readonly ComboBox _mergeMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 165 };
    private readonly NumericUpDown _minutes = new() { Minimum = 1, Maximum = int.MaxValue, Value = ParkingPresenceMerge.DefaultMinutes, Width = 70 };
    private int _reportMinutes = ParkingPresenceMerge.DefaultMinutes;
    private readonly RadDateTimePicker _from = CreateDatePicker(), _to = CreateDatePicker();
    private readonly DataGridView _periods = new()
    {
        Dock = DockStyle.Fill, Visible = false, ReadOnly = true, AllowUserToAddRows = false,
        AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        ForeColor = SystemColors.ControlText
    };
    private long _offset;
    private long? _through, _nextOffset;
    private bool Presence => _mode.SelectedIndex == 1;
    private long? _nextBefore;
    private bool _readingPage, _readingPhoto, _reloadDates;
    private string? _requestedPhotoId;

    internal ParkingHistoryForm(ParkingHistoryStore store, ParkingCamera camera)
    {
        _store = store;
        _cameraId = camera.Id;
        Text = $"{L("Spot history", "تاریخچهٔ جایگاه‌ها")} — {camera.Name}";
        Font = new Font(UiLocalization.FontFamily, UiLocalization.DefaultFontSize);
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(740, 450);
        Size = new Size(940, 620);
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(34, 37, 45);
        ForeColor = Color.WhiteSmoke;
        _grid.RightToLeft = UiLocalization.IsPersian ? RightToLeft.Yes : RightToLeft.No;
        AddColumn("Camera", "دوربین", 1);
        AddColumn("Spot", "جایگاه", 1);
        AddColumn("Monitoring type", "نوع رصد", 1);
        AddColumn("Change", "تغییر وضعیت", 1);
        AddColumn("First observed", "اولین مشاهده", 1.5f);
        AddColumn("Confirmed", "زمان تأیید", 1.5f);
        _grid.SelectionChanged += (_, _) => { if (!_readingPage) SelectPhoto(); };

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
        body.ColumnStyles.Add(new(SizeType.Percent, 100));
        body.RowStyles.Add(new(SizeType.Percent, 55));
        body.RowStyles.Add(new(SizeType.AutoSize));
        body.RowStyles.Add(new(SizeType.Percent, 45));
        body.Controls.Add(_grid, 0, 0);
        body.Controls.Add(_caption, 0, 1);
        body.Controls.Add(_photo, 0, 2);
        var footer = Actions(DockStyle.Bottom);
        _latest = Command(footer, "Refresh", "تازه‌سازی", async () => await LoadPageAsync(null));
        _previous = Command(footer, "Previous", "قبلی", async () => await LoadPageAsync(Math.Max(0, _offset - 50)));
        _previous.Visible = false;
        _older = Command(footer, "Older", "قدیمی‌تر", async () => await LoadPageAsync(Presence ? _nextOffset : _nextBefore));
        _older.Enabled = false;
        CancelButton = Command(footer, "Close", "بستن", Close);
        footer.Controls.Add(_status);
        _periods.RightToLeft = _grid.RightToLeft;
        foreach (var title in new[] { L("Spot / Monitoring type", "جایگاه / نوع رصد"), L("Arrival", "تاریخ و ساعت ورود"),
            L("Departure", "تاریخ و ساعت خروج"), L("Duration (h:mm:ss)", "مدت حضور (ساعت:دقیقه:ثانیه)") })
            _periods.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable });
        _periods.CellContentClick += PresenceCellClick;
        _mode.Items.AddRange([L("Status changes", "تغییر وضعیت‌ها"), L("Time present", "مدت حضور")]);
        _mode.SelectedIndex = 0;
        _mode.AccessibleName = L("History view", "نمای تاریخچه");
        var mergeFilters = Actions(DockStyle.None);
        mergeFilters.Visible = false;
        mergeFilters.Margin = Padding.Empty;
        _mergeMode.AccessibleName = L("Merge intervals", "ادغام بازه‌ها");
        _mergeMode.Items.AddRange([L("Off", "بدون ادغام"), L("Ignore short vacancies", "نادیده گرفتن خالیِ کوتاه"),
            L("Ignore short stays", "نادیده گرفتن حضور کوتاه"), L("Both directions", "هر دو جهت")]);
        _mergeMode.SelectedIndex = (int)ParkingMergeMode.ShortEmpty;
        _minutes.AccessibleName = L("Shorter than (minutes)", "کمتر از (دقیقه)");
        foreach (Control control in new Control[] { _mergeMode, _minutes })
        {
            mergeFilters.Controls.Add(new Label { Text = control.AccessibleName, AutoSize = true, Anchor = AnchorStyles.Left });
            mergeFilters.Controls.Add(control);
        }
        _mergeMode.SelectedIndexChanged += async (_, _) => await ResetFiltersAsync();
        _minutes.TextChanged += async (_, _) =>
        {
            if (!int.TryParse(_minutes.Text, NumberStyles.None, CultureInfo.CurrentCulture, out int minutes) ||
                minutes < 1 || minutes == _reportMinutes) return;
            _reportMinutes = minutes;
            if (_mergeMode.SelectedIndex == (int)ParkingMergeMode.None)
                _mergeMode.SelectedIndex = (int)ParkingMergeMode.ShortEmpty;
            else await ResetFiltersAsync();
        };
        _mode.SelectedIndexChanged += async (_, _) =>
        {
            body.Visible = !Presence;
            _periods.Visible = _previous.Visible = Presence;
            mergeFilters.Visible = Presence;
            _older.Text = Presence ? L("Next", "بعدی") : L("Older", "قدیمی‌تر");
            await LoadPageAsync(null);
        };
        var top = Actions(DockStyle.Top);
        top.Controls.Add(_mode);
        _from.Value = _to.Value = DateTime.Today;
        AddDateFilter(_from, L("From date", "از تاریخ"));
        AddDateFilter(_to, L("To date", "تا تاریخ"));
        top.Controls.Add(mergeFilters);
        void AddDateFilter(RadDateTimePicker picker, string label)
        {
            picker.AccessibleName = label;
            top.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            top.Controls.Add(picker);
            picker.NullableValueChanged += async (_, _) => await ResetFiltersAsync();
        }
        Controls.Add(_periods);
        Controls.Add(body);
        Controls.Add(top);
        Controls.Add(footer);
        Shown += async (_, _) => await LoadPageAsync(null);
    }

    private async Task ResetFiltersAsync()
    {
        _grid.Rows.Clear();
        _periods.Rows.Clear();
        _offset = 0;
        _nextBefore = _nextOffset = _through = null;
        if (_readingPage) { _reloadDates = true; return; }
        await LoadPageAsync(null);
    }

    private static RadDateTimePicker CreateDatePicker()
    {
        var culture = new CultureInfo(UiLocalization.IsPersian ? "fa-IR" : "en-US", false);
        culture.DateTimeFormat.Calendar = UiLocalization.IsPersian ? new PersianCalendar() : new GregorianCalendar();
        var picker = new RadDateTimePicker
        {
            Width = 128, Culture = culture, Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy/MM/dd",
            ReadOnly = false, RightToLeft = UiLocalization.IsPersian ? RightToLeft.Yes : RightToLeft.No
        };
        picker.DateTimePickerElement.Calendar.HeaderNavigationMode = HeaderNavigationMode.Zoom;
        return picker;
    }

    private void AddColumn(string english, string persian, float weight) =>
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = L(english, persian), FillWeight = weight * 100, SortMode = DataGridViewColumnSortMode.NotSortable
        });

    private async Task LoadPageAsync(long? before)
    {
        if (_readingPage) return;
        if (_from.NullableValue is not DateTime start || _to.NullableValue is not DateTime end ||
            start.Date > end.Date || end.Date == DateTime.MaxValue.Date)
        {
            _status.Text = L("Enter a valid date range.", "بازهٔ تاریخ معتبر وارد کنید.");
            _older.Enabled = _previous.Enabled = false;
            return;
        }
        DateTimeOffset from = start.Date.ToUniversalTime();
        DateTimeOffset until = end.Date.AddDays(1).ToUniversalTime();
        _readingPage = true;
        _mode.Enabled = _previous.Enabled = _latest.Enabled = _older.Enabled = false;
        _status.Text = L("Loading…", "در حال دریافت…");
        try
        {
            if (Presence)
            {
                var merge = new ParkingPresenceMerge((ParkingMergeMode)_mergeMode.SelectedIndex, _reportMinutes);
                var report = await Task.Run(() => _store.ReadPresenceGroups(_cameraId, before ?? 0, before.HasValue ? _through : null,
                    fromUtc: from, untilUtc: until, merge: merge));
                if (IsDisposed || Disposing || _reloadDates) return;
                _offset = before ?? 0;
                _through = report.Through;
                _nextOffset = report.NextOffset;
                await DisplayPresenceAsync(report, from, until, merge);
                if (IsDisposed || Disposing || _reloadDates) return;
                _status.Text = report.Items.Count == 0 ? L("No recorded periods", "دوره‌ای ثبت نشده است") : "";
                return;
            }
            var page = await Task.Run(() => _store.Read(_cameraId, before, 50, from, until));
            if (IsDisposed || Disposing || _reloadDates) return;
            _grid.Rows.Clear();
            foreach (var item in page.Items)
            {
                bool person = item.TargetType == ParkingTarget.Person;
                string change = person ? (item.State == "occupied" ? L("Arrived", "حاضر شد") : L("Left", "غایب شد"))
                    : (item.State == "occupied" ? L("Became occupied", "پُر شد") : L("Became empty", "خالی شد"));
                int index = _grid.Rows.Add(item.CameraName, item.SpotName, person ? L("Person", "انسان") : L("Vehicle", "خودرو"), change,
                    item.FirstObservedAtUtc.ToLocalTime().ToString("G"), item.ConfirmedAtUtc.ToLocalTime().ToString("G"));
                _grid.Rows[index].Tag = item;
            }
            if (_grid.Rows.Count > 0) _grid.CurrentCell = _grid.Rows[0].Cells[0];
            _nextBefore = page.NextBefore;
            _status.Text = page.Items.Count == 0 ? L("No recorded changes", "تغییر وضعیتی ثبت نشده است") : "";
        }
        catch (Exception)
        {
            if (!IsDisposed && !Disposing) _status.Text = L("Unable to read history.", "خواندن تاریخچه ممکن نشد.");
        }
        finally
        {
            _readingPage = false;
            if (!IsDisposed && !Disposing)
            {
                _mode.Enabled = _latest.Enabled = true;
                _previous.Enabled = Presence && _offset > 0;
                _older.Enabled = Presence ? _nextOffset.HasValue : _nextBefore.HasValue;
                if (_reloadDates)
                {
                    _reloadDates = false;
                    await LoadPageAsync(null);
                }
                else if (!Presence) SelectPhoto();
            }
        }
    }

    private void SelectPhoto()
    {
        var record = _grid.CurrentRow?.Tag as ParkingHistoryEvent;
        _photo.AccessibleName = record?.TargetType == ParkingTarget.Person ? L("Person on arrival", "فرد هنگام حضور") : L("Vehicle at occupancy", "خودرو هنگام پُر شدن");
        _requestedPhotoId = record is { HasPhoto: true } ? record.Id : null;
        ReplacePhoto(null);
        _caption.Text = record is null ? "" : record.HasPhoto ? _photo.AccessibleName : L("No photo", "بدون عکس");
        if (!_readingPhoto && _requestedPhotoId is not null) _ = LoadPhotoAsync();
    }

    private async Task LoadPhotoAsync()
    {
        _readingPhoto = true;
        try
        {
            while (_requestedPhotoId is { } id && !IsDisposed && !Disposing)
            {
                Bitmap? image = null;
                try
                {
                    image = await Task.Run(() =>
                    {
                        using var file = _store.OpenPhoto(id);
                        if (file is null) return null;
                        using var decoded = Image.FromStream(file);
                        return new Bitmap(decoded);
                    });
                }
                catch (Exception) { /* A missing or unreadable photo leaves the event visible. */ }
                if (IsDisposed || Disposing || _requestedPhotoId != id)
                {
                    image?.Dispose();
                    continue;
                }
                ReplacePhoto(image);
                if (image is null) _caption.Text = L("Photo unavailable", "عکس در دسترس نیست");
                return;
            }
        }
        finally { _readingPhoto = false; }
    }

    private void ReplacePhoto(Image? image)
    {
        var previous = _photo.Image;
        _photo.Image = image;
        previous?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _requestedPhotoId = null; ReplacePhoto(null); }
        base.Dispose(disposing);
    }
}
