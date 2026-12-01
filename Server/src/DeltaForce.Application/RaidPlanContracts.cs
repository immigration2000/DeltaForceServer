namespace DeltaForce.Application;

public enum RaidEventSelection { PreRaid, DuringRaid }
public enum RaidEventPhase { Selected, Triggered, Completed }
public sealed record RaidSpawnAssignment(Guid PlayerId, string SpawnGroupId, string SpawnPointId);
public sealed record RaidExtractionAssignment(Guid PlayerId, string[] ExtractionIds);
public sealed record RaidEventReport(Guid RequestId, Guid EventInstanceId, string EventId,
    RaidEventSelection SelectionMode, RaidEventPhase Phase);
public sealed record RaidPlanRequest(Guid RequestId, Guid SquadId, string MapId, int ServerSeed,
    string DefinitionVersion, string RaidDefinitionVersion, RaidSpawnAssignment[] SquadSpawnAssignments,
    RaidExtractionAssignment[] ExtractionAssignments, RaidEventReport[] SelectedEvents);
