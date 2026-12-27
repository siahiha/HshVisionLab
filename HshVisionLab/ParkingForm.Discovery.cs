namespace HshVisionLab;

internal sealed partial class ParkingForm
{
    private readonly TextBox _discoveryLabel = new() { Text = "A", Width = 55, MaxLength = 32 };
    private readonly NumericUpDown _discoveryStart = new() { Minimum = 1, Maximum = 1_000_000_000, Value = 1, Width = 78 };
    private readonly NumericUpDown _discoveryDuration = new() { Minimum = 5, Maximum = 30, Value = 10, Width = 50 };
    private readonly FlowLayoutPanel _discoveryInputs = new() { AutoSize = true, WrapContents = false, Margin = new(2) };
    private Button _discover = null!;
    private CancellationTokenSource? _discovery;

    private void InitializeDiscovery()
    {
        _discoveryInputs.RightToLeft = UiLocalization.IsPersian ? RightToLeft.Yes : RightToLeft.No;
        void Field(string english, string persian, Control control)
        {
            var label = new Label { Text = L(english, persian), AutoSize = true, Margin = new(3, 6, 3, 0) };
            control.AccessibleName = label.Text;
            _discoveryInputs.Controls.Add(label);
            _discoveryInputs.Controls.Add(control);
        }
        Field("Label", "برچسب", _discoveryLabel);
        Field("Start number", "شمارهٔ شروع", _discoveryStart);
        Field("Duration (s)", "مدت (ثانیه)", _discoveryDuration);
        _footer.Controls.Add(_discoveryInputs);
        _discover = Command(_footer, "Auto define", "تعریف خودکار", async () => await DiscoverSpotsAsync());
    }

    private void UpdateDiscoveryCommands(bool showSpots)
    {
        bool running = _discovery is not null;
        _discover.Visible = showSpots && (_draft is not null || Selected is not null) && (_canvas.SelectedId is null || running);
        _discoveryInputs.Visible = _discover.Visible;
        _discoveryInputs.Enabled = !running;
        _discover.Text = running ? L("Stop", "توقف") : L("Auto define", "تعریف خودکار");
        _discover.Enabled = running || _preview is null;
        _canvas.Enabled = _fields.Enabled = _cameraProperties.Enabled = _editTabs.Enabled = !running;
        _save.Enabled = _remove.Enabled = _spotPicker.Enabled = !running;
        _place.Enabled = !running && !_canvas.Placing;
        _refresh.Enabled = !running && _preview is null;
    }

    private async Task DiscoverSpotsAsync()
    {
        if (_discovery is not null) { _discovery.Cancel(); return; }
        if (_preview is not null || !FinishName()) return;
        if (_draft is null && Selected is { } saved) Edit(saved, false);
        if (_draft is null) return;
        using var request = new CancellationTokenSource();
        _discovery = request;
        var current = _draft;
        UpdateCommands();
        _status.Tag = true;
        _status.Visible = true;
        try
        {
            var options = new ParkingDiscoveryOptions(_discoveryLabel.Text, (int)_discoveryStart.Value, (int)_discoveryDuration.Value);
            options.Validate();
            var draft = ReadFields();
            var camera = _store.PreparePreview(draft with { Spots = [] }) with { Spots = draft.Spots };
            var progress = new Progress<int>(value =>
            {
                if (!request.IsCancellationRequested && !IsDisposed && ReferenceEquals(_discovery, request))
                    _status.Text = L($"Checking… {value}/{options.DurationSeconds}", $"در حال بررسی… {value}/{options.DurationSeconds}");
            });
            _status.Text = L("Checking…", "در حال بررسی…");
            var result = await Task.Run(() => _sampler.DiscoverSpotsAsync(camera, options, request.Token, progress), request.Token);
            if (request.IsCancellationRequested || IsDisposed || !ReferenceEquals(_draft, current)) return;
            if (camera.Revision > 0) _store.PrepareSourceTest(camera);
            _canvas.CloseNameEditor();
            _canvas.Placing = false;
            _canvas.SetSpots(result.Spots);
            UpdateSpotPicker();
            DisplaySample(result.Sample);
            _canvas.ReviewBoxes = result.ReviewBoxes;
            _canvas.Invalidate();
            _status.Text = L($"Added: {result.Added} · Updated: {result.Updated} · Needs review: {result.NeedsReview}",
                $"افزوده: {result.Added} · اصلاح‌شده: {result.Updated} · نیازمند بازبینی: {result.NeedsReview}");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!IsDisposed) _status.Text = L("Cancelled", "لغو شد");
        }
        catch (ParkingSettingsException ex) when (ex.Code is "invalid_discovery_options" or "parking_insufficient_samples" or "discovery_busy" or "discovery_capacity")
        {
            if (!IsDisposed) _status.Text = ex.Code switch
            {
                "invalid_discovery_options" => L("Enter a label, a start number from 1 to 1,000,000,000 and a duration from 5 to 30 seconds.", "برچسب، شمارهٔ شروع از ۱ تا ۱٬۰۰۰٬۰۰۰٬۰۰۰ و مدت از ۵ تا ۳۰ ثانیه وارد کنید."),
                "parking_insufficient_samples" => L("The check could not finish. Increase the duration and try again.", "بررسی کامل نشد. مدت بررسی را بیشتر کنید و دوباره تلاش کنید."),
                "discovery_busy" => L("Another check is in progress. Try again shortly.", "بررسی دیگری در حال انجام است. کمی بعد دوباره تلاش کنید."),
                _ => L("Too many items. Choose a smaller view.", "تعداد موارد زیاد است. محدودهٔ کوچک‌تری انتخاب کنید.")
            };
        }
        catch (Exception ex) { if (!IsDisposed && !request.IsCancellationRequested) ShowError(ex); }
        finally
        {
            if (ReferenceEquals(_discovery, request)) _discovery = null;
            if (!IsDisposed) UpdateCommands();
        }
    }
}
