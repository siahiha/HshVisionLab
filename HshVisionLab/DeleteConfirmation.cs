namespace HshVisionLab;

internal static class DeleteConfirmation
{
    internal static Task<bool> ConfirmAsync(Form owner, string target)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new Form { Text = ParkingForm.L("Confirm deletion", "تأیید حذف"), Size = new Size(390, 160),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, Font = owner.Font, BackColor = owner.BackColor, ForeColor = owner.ForeColor };
        var bar = ParkingForm.Actions(DockStyle.Bottom);
        bool confirmed = false;
        ParkingForm.Command(bar, "Delete", "حذف", () => { confirmed = true; dialog.Close(); });
        var cancel = ParkingForm.Command(bar, "Cancel", "انصراف", dialog.Close);
        dialog.CancelButton = cancel;
        dialog.AcceptButton = cancel;
        dialog.Controls.Add(new Label { Text = target, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        dialog.Controls.Add(bar);
        owner.Enabled = false;
        dialog.FormClosed += (_, _) => { if (!owner.IsDisposed) owner.Enabled = true; result.TrySetResult(confirmed); };
        dialog.Show(owner);
        return result.Task;
    }
}
