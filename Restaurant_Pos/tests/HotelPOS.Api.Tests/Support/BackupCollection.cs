namespace HotelPOS.Api.Tests;

/// <summary>BackupService serialises backups with a process-wide gate (correct in production: one database per
/// process). Every test host here shares one process, so test classes that run Day End or "Backup now" must not run
/// in parallel with each other, otherwise one gets "A backup is already running" (seen as the Scenario H 422).</summary>
internal static class BackupCollection
{
    public const string Name = "Backup gate (serial)";
}

[Xunit.CollectionDefinition(BackupCollection.Name)]
public sealed class BackupCollectionDefinition;
