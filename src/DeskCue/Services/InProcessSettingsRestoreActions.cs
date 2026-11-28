namespace DeskCue.Services;

using DeskCue.Contracts;

/// <summary>
/// In-process default of <see cref="ISettingsRestoreActions"/>: a thin
/// wrapper over the App-owned backup and attachment-health services.
/// </summary>
public sealed class InProcessSettingsRestoreActions : ISettingsRestoreActions
{
    private readonly DeskCueDataBackupService _dataBackupService;
    private readonly DeskCueAttachmentHealthService _attachmentHealthService;

    public InProcessSettingsRestoreActions(
        DeskCueDataBackupService dataBackupService,
        DeskCueAttachmentHealthService attachmentHealthService)
    {
        _dataBackupService = dataBackupService;
        _attachmentHealthService = attachmentHealthService;
    }

    public Task<DeskCueRestorePreparation> PrepareRestoreAsync(string archivePath) =>
        _dataBackupService.PrepareRestoreAsync(archivePath);

    public Task<bool> ConfirmPendingFullRestoreAsync() =>
        _dataBackupService.ConfirmPendingFullRestoreAsync();

    public Task CancelPendingRestoreAsync() =>
        _dataBackupService.CancelPendingRestoreAsync();

    public Task<IReadOnlyList<DeskCueBackupSnapshotInfo>> GetSnapshotInventoryAsync() =>
        _dataBackupService.GetSnapshotInventoryAsync();

    public Task DeleteSnapshotAsync(string snapshotPath) =>
        _dataBackupService.DeleteSnapshotAsync(snapshotPath);

    public Task<DeskCueAttachmentHealthReport> ScanAttachmentHealthAsync() =>
        _attachmentHealthService.ScanAsync();
}
