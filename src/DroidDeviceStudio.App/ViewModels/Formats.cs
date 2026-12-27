using System.Globalization;
using System.Text;
using DroidDeviceStudio.App.Resources;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Parsed format strings from the resources. The UI language is fixed per process (switching needs a
/// restart), so parsing once is safe.
/// </summary>
internal static class Formats
{
    public static readonly CompositeFormat AndroidVersionShort = CompositeFormat.Parse(Strings.AndroidVersionShortFormat);
    public static readonly CompositeFormat AndroidVersionLong = CompositeFormat.Parse(Strings.AndroidVersionLongFormat);
    public static readonly CompositeFormat AccessibleDevice = CompositeFormat.Parse(Strings.AccessibleDeviceFormat);
    public static readonly CompositeFormat StorageUsed = CompositeFormat.Parse(Strings.StorageUsedFormat);
    public static readonly CompositeFormat StorageFree = CompositeFormat.Parse(Strings.StorageFreeFormat);
    public static readonly CompositeFormat Gigabytes = CompositeFormat.Parse(Strings.SizeGigabytesFormat);
    public static readonly CompositeFormat BatteryLevel = CompositeFormat.Parse(Strings.BatteryLevelFormat);
    public static readonly CompositeFormat Percent = CompositeFormat.Parse(Strings.PercentFormat);
    public static readonly CompositeFormat Estimate = CompositeFormat.Parse(Strings.EstimateFormat);
    public static readonly CompositeFormat Temperature = CompositeFormat.Parse(Strings.TemperatureFormat);
    public static readonly CompositeFormat Voltage = CompositeFormat.Parse(Strings.VoltageFormat);
    public static readonly CompositeFormat ColorCodeOnly = CompositeFormat.Parse(Strings.ColorCodeOnlyFormat);
    public static readonly CompositeFormat AppsCount = CompositeFormat.Parse(Strings.AppsCountFormat);
    public static readonly CompositeFormat AppsAccessible = CompositeFormat.Parse(Strings.AppsAccessibleFormat);
    public static readonly CompositeFormat AppConfirmDisable = CompositeFormat.Parse(Strings.AppConfirmDisableFormat);
    public static readonly CompositeFormat AppConfirmDisableSystem = CompositeFormat.Parse(Strings.AppConfirmDisableSystemFormat);
    public static readonly CompositeFormat AppConfirmUninstall = CompositeFormat.Parse(Strings.AppConfirmUninstallFormat);
    public static readonly CompositeFormat AppConfirmRemoveSystem = CompositeFormat.Parse(Strings.AppConfirmRemoveSystemFormat);
    public static readonly CompositeFormat AppDisabled = CompositeFormat.Parse(Strings.AppDisabledFormat);
    public static readonly CompositeFormat AppEnabled = CompositeFormat.Parse(Strings.AppEnabledFormat);
    public static readonly CompositeFormat AppRemoved = CompositeFormat.Parse(Strings.AppRemovedFormat);
    public static readonly CompositeFormat DebloatListOnDevice = CompositeFormat.Parse(Strings.DebloatListOnDeviceFormat);
    public static readonly CompositeFormat DebloatSelected = CompositeFormat.Parse(Strings.DebloatSelectedFormat);
    public static readonly CompositeFormat DebloatConfirm = CompositeFormat.Parse(Strings.DebloatConfirmFormat);
    public static readonly CompositeFormat DebloatConfirmRisky = CompositeFormat.Parse(Strings.DebloatConfirmRiskyFormat);
    public static readonly CompositeFormat DebloatConfirmUserApps = CompositeFormat.Parse(Strings.DebloatConfirmUserAppsFormat);
    public static readonly CompositeFormat DebloatProgress = CompositeFormat.Parse(Strings.DebloatProgressFormat);
    public static readonly CompositeFormat DebloatSummaryRemoved = CompositeFormat.Parse(Strings.DebloatSummaryRemovedFormat);
    public static readonly CompositeFormat DebloatSummaryRestored = CompositeFormat.Parse(Strings.DebloatSummaryRestoredFormat);
    public static readonly CompositeFormat DebloatSummaryDisabled = CompositeFormat.Parse(Strings.DebloatSummaryDisabledFormat);
    public static readonly CompositeFormat DebloatSummarySkipped = CompositeFormat.Parse(Strings.DebloatSummarySkippedFormat);
    public static readonly CompositeFormat DebloatSummaryFailed = CompositeFormat.Parse(Strings.DebloatSummaryFailedFormat);
    public static readonly CompositeFormat SecurityFrpActiveMany = CompositeFormat.Parse(Strings.SecurityFrpActiveManyFormat);
    public static readonly CompositeFormat SecurityPatchOld = CompositeFormat.Parse(Strings.SecurityPatchOldFormat);
    public static readonly CompositeFormat ScreenshotSaved = CompositeFormat.Parse(Strings.ScreenshotSavedFormat);
    public static readonly CompositeFormat MirrorRecordingSaved = CompositeFormat.Parse(Strings.MirrorRecordingSavedFormat);
    public static readonly CompositeFormat ContactsImportStarted = CompositeFormat.Parse(Strings.ContactsImportStartedFormat);
    public static readonly CompositeFormat ContactsImportNotVcard = CompositeFormat.Parse(Strings.ContactsImportNotVcardFormat);
    public static readonly CompositeFormat ContactsExportMissing = CompositeFormat.Parse(Strings.ContactsExportMissingFormat);
    public static readonly CompositeFormat ContactsExported = CompositeFormat.Parse(Strings.ContactsExportedFormat);
    public static readonly CompositeFormat ContactsExporting = CompositeFormat.Parse(Strings.ContactsExportingFormat);
    public static readonly CompositeFormat ContactsCountFiltered = CompositeFormat.Parse(Strings.ContactsCountFilteredFormat);
    public static readonly CompositeFormat MessagesSmsCount = CompositeFormat.Parse(Strings.MessagesSmsCountFormat);
    public static readonly CompositeFormat MessagesCallsCount = CompositeFormat.Parse(Strings.MessagesCallsCountFormat);
    public static readonly CompositeFormat MessagesReadingAttachments = CompositeFormat.Parse(Strings.MessagesReadingAttachmentsFormat);
    public static readonly CompositeFormat MessagesAttachmentsMissing = CompositeFormat.Parse(Strings.MessagesAttachmentsMissingFormat);
    public static readonly CompositeFormat MessagesAttachmentSaved = CompositeFormat.Parse(Strings.MessagesAttachmentSavedFormat);
    public static readonly CompositeFormat MessagesExported = CompositeFormat.Parse(Strings.MessagesExportedFormat);
    public static readonly CompositeFormat BackupPasswordTooShort = CompositeFormat.Parse(Strings.BackupPasswordTooShortFormat);
    public static readonly CompositeFormat BackupProgressBytes = CompositeFormat.Parse(Strings.BackupProgressBytesFormat);
    public static readonly CompositeFormat BackupProgressCount = CompositeFormat.Parse(Strings.BackupProgressCountFormat);
    public static readonly CompositeFormat BackupResultFiles = CompositeFormat.Parse(Strings.BackupResultFilesFormat);
    public static readonly CompositeFormat BackupResultFilesFailed = CompositeFormat.Parse(Strings.BackupResultFilesFailedFormat);
    public static readonly CompositeFormat BackupResultApps = CompositeFormat.Parse(Strings.BackupResultAppsFormat);
    public static readonly CompositeFormat BackupResultAppsFailed = CompositeFormat.Parse(Strings.BackupResultAppsFailedFormat);
    public static readonly CompositeFormat BackupResultContacts = CompositeFormat.Parse(Strings.BackupResultContactsFormat);
    public static readonly CompositeFormat BackupResultMessages = CompositeFormat.Parse(Strings.BackupResultMessagesFormat);
    public static readonly CompositeFormat BackupPartSdCard = CompositeFormat.Parse(Strings.BackupPartSdCardFormat);

    public static readonly CompositeFormat RestoreResultNoCard = CompositeFormat.Parse(Strings.RestoreResultNoCardFormat);

    public static readonly CompositeFormat BackupResultSettings = CompositeFormat.Parse(Strings.BackupResultSettingsFormat);

    public static readonly CompositeFormat RestoreSettingsDifferent = CompositeFormat.Parse(Strings.RestoreSettingsDifferentFormat);

    public static readonly CompositeFormat RestoreSettingsChange = CompositeFormat.Parse(Strings.RestoreSettingsChangeFormat);

    public static readonly CompositeFormat RestoreSettingsWifi = CompositeFormat.Parse(Strings.RestoreSettingsWifiFormat);

    public static readonly CompositeFormat RestoreSettingsApplied = CompositeFormat.Parse(Strings.RestoreSettingsAppliedFormat);

    public static readonly CompositeFormat RestoreSettingsToneMissing = CompositeFormat.Parse(Strings.RestoreSettingsToneMissingFormat);

    public static readonly CompositeFormat RestoreSettingsNotOnDevice = CompositeFormat.Parse(Strings.RestoreSettingsNotOnDeviceFormat);

    public static readonly CompositeFormat SettingVolumeValue = CompositeFormat.Parse(Strings.SettingVolumeValueFormat);

    public static readonly CompositeFormat SettingSeconds = CompositeFormat.Parse(Strings.SettingSecondsFormat);

    public static readonly CompositeFormat SettingMinutes = CompositeFormat.Parse(Strings.SettingMinutesFormat);

    public static readonly CompositeFormat BrowserOverview = CompositeFormat.Parse(Strings.BrowserOverviewFormat);

    public static readonly CompositeFormat BrowserDeleteRunConfirm = CompositeFormat.Parse(Strings.BrowserDeleteRunConfirmFormat);

    public static readonly CompositeFormat BrowserDeleteBackupConfirm = CompositeFormat.Parse(Strings.BrowserDeleteBackupConfirmFormat);

    public static readonly CompositeFormat BrowserFolderFiles = CompositeFormat.Parse(Strings.BrowserFolderFilesFormat);

    public static readonly CompositeFormat BrowserSelection = CompositeFormat.Parse(Strings.BrowserSelectionFormat);

    public static readonly CompositeFormat BrowserSdCard = CompositeFormat.Parse(Strings.BrowserSdCardFormat);

    public static readonly CompositeFormat BrowserSearchMore = CompositeFormat.Parse(Strings.BrowserSearchMoreFormat);

    public static readonly CompositeFormat BrowserSearchHits = CompositeFormat.Parse(Strings.BrowserSearchHitsFormat);

    public static readonly CompositeFormat BrowserCopyProgress = CompositeFormat.Parse(Strings.BrowserCopyProgressFormat);

    public static readonly CompositeFormat BrowserCopied = CompositeFormat.Parse(Strings.BrowserCopiedFormat);

    public static readonly CompositeFormat BrowserRestoreConfirm = CompositeFormat.Parse(Strings.BrowserRestoreConfirmFormat);

    public static readonly CompositeFormat BrowserRestoreProgress = CompositeFormat.Parse(Strings.BrowserRestoreProgressFormat);

    public static readonly CompositeFormat BrowserAttachments = CompositeFormat.Parse(Strings.BrowserAttachmentsFormat);

    public static readonly CompositeFormat BrowserContactsCount = CompositeFormat.Parse(Strings.BrowserContactsCountFormat);

    public static readonly CompositeFormat BrowserConversationsCount = CompositeFormat.Parse(Strings.BrowserConversationsCountFormat);

    public static readonly CompositeFormat BrowserCallsCount = CompositeFormat.Parse(Strings.BrowserCallsCountFormat);

    public static readonly CompositeFormat BrowserFiltered = CompositeFormat.Parse(Strings.BrowserFilteredFormat);
    public static readonly CompositeFormat StorageSpeedValue = CompositeFormat.Parse(Strings.StorageSpeedValueFormat);

    public static readonly CompositeFormat StorageSpeedClass = CompositeFormat.Parse(Strings.StorageSpeedClassFormat);

    public static readonly CompositeFormat StorageWearUsed = CompositeFormat.Parse(Strings.StorageWearUsedFormat);

    public static readonly CompositeFormat PowerMilliamps = CompositeFormat.Parse(Strings.PowerMilliampsFormat);

    public static readonly CompositeFormat PowerVolts = CompositeFormat.Parse(Strings.PowerVoltsFormat);

    public static readonly CompositeFormat PowerWatts = CompositeFormat.Parse(Strings.PowerWattsFormat);

    public static readonly CompositeFormat PowerCelsius = CompositeFormat.Parse(Strings.PowerCelsiusFormat);

    public static readonly CompositeFormat HardwareDisplayNumber = CompositeFormat.Parse(Strings.HardwareDisplayNumberFormat);

    public static readonly CompositeFormat HardwareDisplayValue = CompositeFormat.Parse(Strings.HardwareDisplayValueFormat);

    public static readonly CompositeFormat HardwareDisplaySize = CompositeFormat.Parse(Strings.HardwareDisplaySizeFormat);

    public static readonly CompositeFormat HardwareMegapixels = CompositeFormat.Parse(Strings.HardwareMegapixelsFormat);


    public static readonly CompositeFormat BluetoothPaired = CompositeFormat.Parse(Strings.BluetoothPairedFormat);

    public static readonly CompositeFormat MirrorDisplayNumber = CompositeFormat.Parse(Strings.MirrorDisplayNumberFormat);

    public static readonly CompositeFormat MirrorDisplaySize = CompositeFormat.Parse(Strings.MirrorDisplaySizeFormat);

    public static readonly CompositeFormat DeviceFromVendor = CompositeFormat.Parse(Strings.DeviceFromVendorFormat);

    public static readonly CompositeFormat AppsNotInstalledAnymore = CompositeFormat.Parse(Strings.AppsNotInstalledAnymoreFormat);

    public static readonly CompositeFormat AppsSystemAppHidden = CompositeFormat.Parse(Strings.AppsSystemAppHiddenFormat);

    public static readonly CompositeFormat TransferMedia = CompositeFormat.Parse(Strings.TransferMediaFormat);

    public static readonly CompositeFormat TransferOther = CompositeFormat.Parse(Strings.TransferOtherFormat);

    public static readonly CompositeFormat TransferApps = CompositeFormat.Parse(Strings.TransferAppsFormat);

    public static readonly CompositeFormat TransferExisting = CompositeFormat.Parse(Strings.TransferExistingFormat);

    public static readonly CompositeFormat TransferSpace = CompositeFormat.Parse(Strings.TransferSpaceFormat);

    public static readonly CompositeFormat TransferResultFiles = CompositeFormat.Parse(Strings.TransferResultFilesFormat);

    public static readonly CompositeFormat TransferResultApps = CompositeFormat.Parse(Strings.TransferResultAppsFormat);

    public static readonly CompositeFormat TransferResultMessages = CompositeFormat.Parse(Strings.TransferResultMessagesFormat);

    public static readonly CompositeFormat TransferResultContacts = CompositeFormat.Parse(Strings.TransferResultContactsFormat);

    public static readonly CompositeFormat CrashMailSubject = CompositeFormat.Parse(Strings.CrashMailSubjectFormat);

    public static readonly CompositeFormat BackupResultSkipped = CompositeFormat.Parse(Strings.BackupResultSkippedFormat);
    public static readonly CompositeFormat RestoreResultFiles = CompositeFormat.Parse(Strings.RestoreResultFilesFormat);
    public static readonly CompositeFormat RestoreResultApps = CompositeFormat.Parse(Strings.RestoreResultAppsFormat);
    public static readonly CompositeFormat RestoreResultAppsFailed = CompositeFormat.Parse(Strings.RestoreResultAppsFailedFormat);
    public static readonly CompositeFormat RestoreResultMessages = CompositeFormat.Parse(Strings.RestoreResultMessagesFormat);
    public static readonly CompositeFormat BackupThisDevice = CompositeFormat.Parse(Strings.BackupThisDeviceFormat);
    public static readonly CompositeFormat BackupSummary = CompositeFormat.Parse(Strings.BackupSummaryFormat);
    public static readonly CompositeFormat BackupSnapshotTitle = CompositeFormat.Parse(Strings.BackupSnapshotTitleFormat);
    public static readonly CompositeFormat ContactsCount = CompositeFormat.Parse(Strings.ContactsCountFormat);
    public static readonly CompositeFormat AppRestored = CompositeFormat.Parse(Strings.AppRestoredFormat);
    public static readonly CompositeFormat AppInstalled = CompositeFormat.Parse(Strings.AppInstalledFormat);
    public static readonly CompositeFormat AppInstallNotAppFile = CompositeFormat.Parse(Strings.AppInstallNotAppFileFormat);
    public static readonly CompositeFormat AppExported = CompositeFormat.Parse(Strings.AppExportedFormat);
    public static readonly CompositeFormat Megabytes = CompositeFormat.Parse(Strings.SizeMegabytesFormat);
    public static readonly CompositeFormat Kilobytes = CompositeFormat.Parse(Strings.SizeKilobytesFormat);

    /// <summary>Decimal units like Android's own storage screen: 84 MB, 1.2 GB.</summary>
    public static string Bytes(long bytes) => bytes switch
    {
        >= 1_000_000_000 => string.Format(CultureInfo.CurrentCulture, Gigabytes, (bytes / 1e9).ToString("0.#", CultureInfo.CurrentCulture)),
        >= 1_000_000 => string.Format(CultureInfo.CurrentCulture, Megabytes, (bytes / 1e6).ToString(bytes >= 10_000_000 ? "0" : "0.#", CultureInfo.CurrentCulture)),
        _ => string.Format(CultureInfo.CurrentCulture, Kilobytes, Math.Max(0, (int)Math.Round(bytes / 1e3)).ToString(CultureInfo.CurrentCulture)),
    };

    public static readonly CompositeFormat CapabilityAndroidTooOld =CompositeFormat.Parse(Strings.CapabilityAndroidTooOldFormat);
    public static readonly CompositeFormat CapabilityApiLevel = CompositeFormat.Parse(Strings.CapabilityApiLevelFormat);
    public static readonly CompositeFormat DriverIssueTitle =CompositeFormat.Parse(Strings.DriverIssueTitleFormat);

    public static readonly CompositeFormat DriverInstallText = CompositeFormat.Parse(Strings.DriverInstallTextFormat);

    public static readonly CompositeFormat DriverDownloading = CompositeFormat.Parse(Strings.DriverDownloadingFormat);

    public static readonly CompositeFormat DriverInstallFailedCode = CompositeFormat.Parse(Strings.DriverInstallFailedCodeFormat);
    public static readonly CompositeFormat LogLineCount = CompositeFormat.Parse(Strings.LogLineCountFormat);
    public static readonly CompositeFormat CrashCount = CompositeFormat.Parse(Strings.CrashCountFormat);
    public static readonly CompositeFormat CrashOverviewNone = CompositeFormat.Parse(Strings.CrashOverviewNoneFormat);
    public static readonly CompositeFormat CrashOverviewProblems = CompositeFormat.Parse(Strings.CrashOverviewProblemsFormat);
    public static readonly CompositeFormat CrashOverviewApps = CompositeFormat.Parse(Strings.CrashOverviewAppsFormat);
    public static readonly CompositeFormat CrashOverviewSince = CompositeFormat.Parse(Strings.CrashOverviewSinceFormat);
    public static readonly CompositeFormat CrashGroupCount = CompositeFormat.Parse(Strings.CrashGroupCountFormat);
    public static readonly CompositeFormat CrashGroupDays = CompositeFormat.Parse(Strings.CrashGroupDaysFormat);
    public static readonly CompositeFormat CrashGroupLast = CompositeFormat.Parse(Strings.CrashGroupLastFormat);
    public static readonly CompositeFormat CrashGroupSameCause = CompositeFormat.Parse(Strings.CrashGroupSameCauseFormat);
    public static readonly CompositeFormat CrashGroupAccessible = CompositeFormat.Parse(Strings.CrashGroupAccessibleFormat);

    public static readonly CompositeFormat FilesSdCard = CompositeFormat.Parse(Strings.FilesSdCardFormat);
    public static readonly CompositeFormat FilesVolumeFree = CompositeFormat.Parse(Strings.FilesVolumeFreeFormat);
    public static readonly CompositeFormat FilesCount = CompositeFormat.Parse(Strings.FilesCountFormat);
    public static readonly CompositeFormat FilesSelected = CompositeFormat.Parse(Strings.FilesSelectedFormat);
    public static readonly CompositeFormat FilesAccessibleFile = CompositeFormat.Parse(Strings.FilesAccessibleFileFormat);
    public static readonly CompositeFormat FilesAccessibleFolder = CompositeFormat.Parse(Strings.FilesAccessibleFolderFormat);
    public static readonly CompositeFormat FilesDropHere = CompositeFormat.Parse(Strings.FilesDropHereFormat);
    public static readonly CompositeFormat FilesConfirmDelete = CompositeFormat.Parse(Strings.FilesConfirmDeleteFormat);
    public static readonly CompositeFormat FilesConfirmDeleteFolder = CompositeFormat.Parse(Strings.FilesConfirmDeleteFolderFormat);
    public static readonly CompositeFormat FilesConfirmDeleteMany = CompositeFormat.Parse(Strings.FilesConfirmDeleteManyFormat);
    public static readonly CompositeFormat FilesDeleted = CompositeFormat.Parse(Strings.FilesDeletedFormat);
    public static readonly CompositeFormat FilesDeletedMany = CompositeFormat.Parse(Strings.FilesDeletedManyFormat);
    public static readonly CompositeFormat FilesCreated = CompositeFormat.Parse(Strings.FilesCreatedFormat);
    public static readonly CompositeFormat FilesRenamed = CompositeFormat.Parse(Strings.FilesRenamedFormat);
    public static readonly CompositeFormat FilesTransferUploading = CompositeFormat.Parse(Strings.FilesTransferUploadingFormat);
    public static readonly CompositeFormat FilesTransferDownloading = CompositeFormat.Parse(Strings.FilesTransferDownloadingFormat);
    public static readonly CompositeFormat FilesTransferAmount = CompositeFormat.Parse(Strings.FilesTransferAmountFormat);
    public static readonly CompositeFormat FilesUploaded = CompositeFormat.Parse(Strings.FilesUploadedFormat);
    public static readonly CompositeFormat FilesDownloaded = CompositeFormat.Parse(Strings.FilesDownloadedFormat);

    public static readonly CompositeFormat MediaAlbum = CompositeFormat.Parse(Strings.MediaAlbumFormat);
    public static readonly CompositeFormat MediaCount = CompositeFormat.Parse(Strings.MediaCountFormat);
    public static readonly CompositeFormat MediaSelected = CompositeFormat.Parse(Strings.MediaSelectedFormat);
    public static readonly CompositeFormat MediaNotMedia = CompositeFormat.Parse(Strings.MediaNotMediaFormat);
    public static readonly CompositeFormat MediaConfirmDelete = CompositeFormat.Parse(Strings.MediaConfirmDeleteFormat);
    public static readonly CompositeFormat MediaOneItem = CompositeFormat.Parse(Strings.MediaOneItemFormat);
    public static readonly CompositeFormat MediaManyItems = CompositeFormat.Parse(Strings.MediaManyItemsFormat);
    public static readonly CompositeFormat MediaDeleted = CompositeFormat.Parse(Strings.MediaDeletedFormat);
    public static readonly CompositeFormat MediaDimensions = CompositeFormat.Parse(Strings.MediaDimensionsFormat);
    public static readonly CompositeFormat BatteryReportSaved = CompositeFormat.Parse(Strings.BatteryReportSavedFormat);
    public static readonly CompositeFormat BatteryReportCapacityOfDesign = CompositeFormat.Parse(Strings.BatteryReportCapacityOfDesignFormat);
    public static readonly CompositeFormat BatteryReportCapacity = CompositeFormat.Parse(Strings.BatteryReportCapacityFormat);
    public static readonly CompositeFormat BatteryReportHealth = CompositeFormat.Parse(Strings.BatteryReportHealthFormat);
    public static readonly CompositeFormat BatteryReportFirstUse = CompositeFormat.Parse(Strings.BatteryReportFirstUseFormat);
    public static readonly CompositeFormat BatteryReportAgeMonths = CompositeFormat.Parse(Strings.BatteryReportAgeMonthsFormat);
    public static readonly CompositeFormat BatteryReportAgeYears = CompositeFormat.Parse(Strings.BatteryReportAgeYearsFormat);
    public static readonly CompositeFormat BatteryReportLevel = CompositeFormat.Parse(Strings.BatteryReportLevelFormat);
    public static readonly CompositeFormat BatteryReportCharging = CompositeFormat.Parse(Strings.BatteryReportChargingFormat);
    public static readonly CompositeFormat BatteryReportDraining = CompositeFormat.Parse(Strings.BatteryReportDrainingFormat);
    public static readonly CompositeFormat BatteryReportWatts = CompositeFormat.Parse(Strings.BatteryReportWattsFormat);
    public static readonly CompositeFormat BatteryReportVolts = CompositeFormat.Parse(Strings.BatteryReportVoltsFormat);
    public static readonly CompositeFormat BatteryReportCelsius = CompositeFormat.Parse(Strings.BatteryReportCelsiusFormat);
    public static readonly CompositeFormat BatteryReportCharger = CompositeFormat.Parse(Strings.BatteryReportChargerFormat);
    public static readonly CompositeFormat BatteryReportMah = CompositeFormat.Parse(Strings.BatteryReportMahFormat);
    public static readonly CompositeFormat BatteryReportDaysHours = CompositeFormat.Parse(Strings.BatteryReportDaysHoursFormat);
    public static readonly CompositeFormat BatteryReportHoursMinutes = CompositeFormat.Parse(Strings.BatteryReportHoursMinutesFormat);
    public static readonly CompositeFormat BatteryReportMinutes = CompositeFormat.Parse(Strings.BatteryReportMinutesFormat);
    public static readonly CompositeFormat BatteryReportShare = CompositeFormat.Parse(Strings.BatteryReportShareFormat);
    public static readonly CompositeFormat StorageCache = CompositeFormat.Parse(Strings.StorageCacheFormat);
    public static readonly CompositeFormat StorageAppDetail = CompositeFormat.Parse(Strings.StorageAppDetailFormat);
    public static readonly CompositeFormat StorageShare = CompositeFormat.Parse(Strings.StorageShareFormat);
    public static readonly CompositeFormat DumpCount = CompositeFormat.Parse(Strings.DumpCountFormat);
    public static readonly CompositeFormat CleanupCaches = CompositeFormat.Parse(Strings.CleanupCachesFormat);
    public static readonly CompositeFormat CleanupThumbnails = CompositeFormat.Parse(Strings.CleanupThumbnailsFormat);
    public static readonly CompositeFormat CleanupSelection = CompositeFormat.Parse(Strings.CleanupSelectionFormat);
    public static readonly CompositeFormat CleanupConfirmFiles = CompositeFormat.Parse(Strings.CleanupConfirmFilesFormat);
    public static readonly CompositeFormat CleanupFreed = CompositeFormat.Parse(Strings.CleanupFreedFormat);

    public static readonly CompositeFormat AndroidVersionWireless = CompositeFormat.Parse(Strings.AndroidVersionWirelessFormat);

    public static readonly CompositeFormat WirelessUsbDone = CompositeFormat.Parse(Strings.WirelessUsbDoneFormat);

    public static readonly CompositeFormat LocationPreview = CompositeFormat.Parse(Strings.LocationPreviewFormat);
    public static readonly CompositeFormat LocationActive = CompositeFormat.Parse(Strings.LocationActiveFormat);

    public static readonly CompositeFormat MediaConfirmTrash = CompositeFormat.Parse(Strings.MediaConfirmTrashFormat);

    public static readonly CompositeFormat MediaTrashed = CompositeFormat.Parse(Strings.MediaTrashedFormat);

    public static readonly CompositeFormat MediaTrashedPartly = CompositeFormat.Parse(Strings.MediaTrashedPartlyFormat);

    public static readonly CompositeFormat MediaRestoredPartly = CompositeFormat.Parse(Strings.MediaRestoredPartlyFormat);

    public static readonly CompositeFormat FilesOpened = CompositeFormat.Parse(Strings.FilesOpenedFormat);

    public static readonly CompositeFormat FilesOpenBlocked = CompositeFormat.Parse(Strings.FilesOpenBlockedFormat);

    public static readonly CompositeFormat MediaMtpConnected = CompositeFormat.Parse(Strings.MediaMtpConnectedFormat);

    public static readonly CompositeFormat MediaViewerPosition = CompositeFormat.Parse(Strings.MediaViewerPositionFormat);

    public static readonly CompositeFormat SetupSimSlot = CompositeFormat.Parse(Strings.SetupSimSlotFormat);

    public static readonly CompositeFormat WipeConsequences = CompositeFormat.Parse(Strings.WipeConsequencesFormat);
    public static readonly CompositeFormat WipeConfirmLabel = CompositeFormat.Parse(Strings.WipeConfirmLabelFormat);
}
