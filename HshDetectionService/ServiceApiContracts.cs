using HshDetectionEngin;

namespace HshDetectionService;

public sealed record ConfigurationUpdateRequest(long Revision, AppSettings? Detection, ServiceSettingsDocument? Service);

public sealed record CreatePersonRequest(string Name);

public sealed record RenamePersonRequest(string Name);

public sealed record BulkDeletePeopleRequest(IReadOnlyList<string> PersonIds);

public sealed record MoveSampleRequest(string TargetPersonId);

public sealed record AddPlateRequest(string PlateText, bool IsPrimary = false, string? Notes = null);

public sealed record PalmPersonSummary(string PersonId, int SampleCount);

public sealed record WebRtcOfferRequest(string Type, string Sdp, int? MaxWidth = null, int? MaxHeight = null);

public sealed record WebRtcSessionDemandRequest(int? MaxWidth = null, int? MaxHeight = null);
