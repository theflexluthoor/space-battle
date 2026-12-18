using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using SpaceBattle.App.Composition;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.App.Demo;

/// <summary>
/// Portable JSON envelope transferred between two independent OS processes for live game migration (PRAC03, LEC05).
/// </summary>
public sealed record CrossProcessMigrationEnvelope(
    int SourceProcessId,
    int Seed,
    int SplitTick,
    int MaxTicks,
    string RadarAtSplitSha256,
    ServerExecutionSnapshot ServerSnapshot);

/// <summary>
/// Verification report produced by Process B after restoring a live battle from Process A's JSON snapshot.
/// </summary>
public sealed record CrossProcessMigrationVerification(
    int SourceProcessId,
    int TargetProcessId,
    bool DifferentOsProcesses,
    int Seed,
    int SplitTick,
    int FinalTick,
    string FinalOutcome,
    int SnapshotJsonBytes,
    bool SplitRadarMatched,
    bool FinalBitExactMatch,
    string FinalRadarSha256);

/// <summary>
/// Executes real two-OS-process battle migration: Process A runs to <c>splitTick</c>, serializes a self-contained
/// <see cref="ServerExecutionSnapshot"/> to disk and exits; Process B restores from disk with zero shared memory,
/// finishes the battle, and proves 100% bit-exact determinism (PRAC03/p2, LEC05/p3).
/// </summary>
public static class CrossProcessMigrationRunner
{
    public const string JsonOutputMarker = "CROSS_PROCESS_RESULT_JSON:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
    };

    public static async Task<CrossProcessMigrationEnvelope> ExportSnapshotToFileAsync(
        string filePath,
        int seed = 4242,
        int splitTick = 10,
        int maxTicks = 24,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        int clampedSplit = Math.Clamp(splitTick, 1, Math.Max(1, maxTicks - 1));
        using SpaceBattleCompositionRoot root = new();
        SessionId sessionId = SessionId.Parse("22222222-2222-2222-2222-222222222222");
        PlayerId firstPlayer = root.CreateNamedPlayerId("proc-alpha");
        PlayerId secondPlayer = root.CreateNamedPlayerId("proc-omega");

        AssembledBattleSetup setup = root.CreateStandardDuelSetup(
            sessionId,
            seed,
            maxTicks,
            withRulePlugins: true,
            firstPlayerId: firstPlayer,
            secondPlayerId: secondPlayer);

        using BattleExecutionServer serverA = new(root.TimeProvider, initialWorkerCount: 2);
        using RoutedSessionHandle handleA = await root
            .RegisterRoutedGameAsync(serverA, setup, preferredWorkerId: "worker-1", cancellationToken)
            .ConfigureAwait(false);

        for (int t = 0; t < clampedSplit; t++)
        {
            _ = await handleA.Proxy.StepTickAsync(cancellationToken).ConfigureAwait(false);
        }

        SectorRadarSnapshot splitRadar = await handleA.Proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        string splitSha = ComputeSha256Hex(JsonSerializer.Serialize(splitRadar));

        ServerExecutionSnapshot snapshot = await root
            .CreateEndpointGateway(serverA)
            .ExecuteGracefulShutdownAndSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);

        CrossProcessMigrationEnvelope envelope = new(
            Environment.ProcessId,
            seed,
            splitRadar.TickNumber,
            maxTicks,
            splitSha,
            snapshot);

        string json = JsonSerializer.Serialize(envelope, JsonOptions);
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            _ = Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(filePath, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return envelope;
    }

    public static async Task<CrossProcessMigrationVerification> ImportSnapshotFromFileAndVerifyAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string rawJson = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        CrossProcessMigrationEnvelope envelope = JsonSerializer.Deserialize<CrossProcessMigrationEnvelope>(rawJson, JsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize CrossProcessMigrationEnvelope.");

        // Fresh Process B Composition Root with ZERO in-memory blueprints from Process A!
        using SpaceBattleCompositionRoot rootB = new();
        Func<GameExecutionSnapshot, RestoredBattleSessionRegistration> restorer = rootB.Container
            .Resolve<Func<GameExecutionSnapshot, RestoredBattleSessionRegistration>>(SpaceBattleCompositionRoot.SnapshotRestorerIoCKey)
            .Value;

        using BattleExecutionServer serverB = await BattleExecutionServer
            .RestoreFromSnapshotAsync(envelope.ServerSnapshot, restorer, rootB.TimeProvider, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        SessionId sessionId = envelope.ServerSnapshot.Games[0].SessionId;
        if (!serverB.TryGetSessionRunner(sessionId, out IBattleSessionRunner? runner)
            || runner is not BattleSessionExecutionProxy restoredProxy)
        {
            throw new InvalidOperationException("Restored session proxy was not found in Process B.");
        }

        SectorRadarSnapshot restoredAtSplit = await restoredProxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        string restoredSplitSha = ComputeSha256Hex(JsonSerializer.Serialize(restoredAtSplit));
        bool splitMatched = string.Equals(envelope.RadarAtSplitSha256, restoredSplitSha, StringComparison.Ordinal);

        while (true)
        {
            SectorRadarSnapshot current = await restoredProxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            if (current.Status != BattleSessionStatus.Running)
            {
                break;
            }

            _ = await restoredProxy.StepTickAsync(cancellationToken).ConfigureAwait(false);
        }

        SectorRadarSnapshot restoredFinal = await restoredProxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        string restoredFinalJson = JsonSerializer.Serialize(restoredFinal);
        string finalSha = ComputeSha256Hex(restoredFinalJson);

        // Independent continuous reference run from tick 0..MaxTicks to prove 100% Bit-Exact replay across processes!
        using SpaceBattleCompositionRoot referenceRoot = new();
        PlayerId refFirst = referenceRoot.CreateNamedPlayerId("proc-alpha");
        PlayerId refSecond = referenceRoot.CreateNamedPlayerId("proc-omega");
        AssembledBattleSetup refSetup = referenceRoot.CreateStandardDuelSetup(
            sessionId,
            envelope.Seed,
            envelope.MaxTicks,
            withRulePlugins: true,
            firstPlayerId: refFirst,
            secondPlayerId: refSecond);
        while (refSetup.Session.Status == BattleSessionStatus.Running)
        {
            _ = refSetup.Session.StepTick();
        }

        string referenceFinalJson = JsonSerializer.Serialize(refSetup.Session.CaptureRadarSnapshot());
        bool finalBitExact = string.Equals(referenceFinalJson, restoredFinalJson, StringComparison.Ordinal);

        return new CrossProcessMigrationVerification(
            envelope.SourceProcessId,
            Environment.ProcessId,
            envelope.SourceProcessId != Environment.ProcessId,
            envelope.Seed,
            envelope.SplitTick,
            restoredFinal.TickNumber,
            restoredFinal.Outcome.Status.ToString(),
            rawJson.Length,
            splitMatched,
            finalBitExact,
            finalSha);
    }

    public static async Task<CrossProcessMigrationVerification> SpawnTwoProcessMigrationDemoAsync(
        int seed = 4242,
        int splitTick = 10,
        int maxTicks = 24,
        CancellationToken cancellationToken = default)
    {
        string tempPath = Path.Combine(
            Path.GetTempPath(),
            string.Create(CultureInfo.InvariantCulture, $"spacebattle-migrate-{Guid.NewGuid():N}.json"));

        try
        {
            (string exePath, string baseArgs) = ResolveAppExecutable();

            string exportArgs = string.Create(
                CultureInfo.InvariantCulture,
                $"{baseArgs}--export-snapshot \"{tempPath}\" {seed} {splitTick} {maxTicks}");
            (int exportCode, string exportOut, string exportErr) = await RunChildProcessAsync(exePath, exportArgs, cancellationToken)
                .ConfigureAwait(false);
            if (exportCode != 0)
            {
                throw new InvalidOperationException($"Process A (--export-snapshot) exited with {exportCode}: {exportErr} {exportOut}");
            }

            string importArgs = string.Create(
                CultureInfo.InvariantCulture,
                $"{baseArgs}--import-snapshot \"{tempPath}\"");
            (int importCode, string importOut, string importErr) = await RunChildProcessAsync(exePath, importArgs, cancellationToken)
                .ConfigureAwait(false);
            if (importCode != 0)
            {
                throw new InvalidOperationException($"Process B (--import-snapshot) exited with {importCode}: {importErr} {importOut}");
            }

            string? markerLine = importOut
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(static line => line.StartsWith(JsonOutputMarker, StringComparison.Ordinal));
            if (markerLine is null)
            {
                throw new InvalidOperationException($"Process B did not emit '{JsonOutputMarker}' payload. Output: {importOut}");
            }

            string payloadJson = markerLine[JsonOutputMarker.Length..];
            return JsonSerializer.Deserialize<CrossProcessMigrationVerification>(payloadJson, JsonOptions)
                ?? throw new InvalidOperationException("Failed to deserialize Process B verification JSON.");
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Ignore transient file lock during temp cleanup.
                }
            }
        }
    }

    public static string SerializeVerificationLine(CrossProcessMigrationVerification verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return JsonOutputMarker + JsonSerializer.Serialize(verification, JsonOptions);
    }

    private static (string Executable, string BaseArgs) ResolveAppExecutable()
    {
        string appDllPath = Path.Combine(AppContext.BaseDirectory, "SpaceBattle.App.dll");
        if (File.Exists(appDllPath))
        {
            return ("dotnet", $"\"{appDllPath}\" ");
        }

        string? currentProc = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(currentProc) && File.Exists(currentProc))
        {
            return (currentProc, string.Empty);
        }

        throw new FileNotFoundException("Could not locate SpaceBattle.App.dll for two-process migration demo.", appDllPath);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunChildProcessAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken)
    {
        using Process process = new();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start child process '{fileName}'.");
        }

        Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        string stdOut = await stdOutTask.ConfigureAwait(false);
        string stdErr = await stdErrTask.ConfigureAwait(false);

        return (process.ExitCode, stdOut, stdErr);
    }

    private static string ComputeSha256Hex(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash);
    }
}
