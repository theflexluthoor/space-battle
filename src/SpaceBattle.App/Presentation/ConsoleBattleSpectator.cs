using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

using SpaceBattle.App.Composition;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Meteorites;
using SpaceBattle.Rules.Refueling;

namespace SpaceBattle.App.Presentation;

/// <summary>
/// Frame telemetry projection passed to <see cref="ConsoleBattleSpectator"/> (Context 6 boundary).
/// </summary>
public sealed record BattleSpectatorFrame(
    SectorRadarSnapshot Radar,
    string WorkerId,
    int ThreadId,
    long MigrationGeneration,
    IReadOnlyList<IDomainEvent> TickEvents,
    BattleRuleTelemetryBundle? RuleBundle,
    bool IsPaused,
    string StatusBanner,
    string? ControlsHint = null,
    Func<PlayerId, string>? PlayerNameResolver = null,
    bool ShowRuleLog = false);

/// <summary>
/// Compact zero-jump 2D console renderer (<c>&lt;= 22</c> lines total so every frame fits standard terminals
/// without scrolling). Uses single-width glyphs, strictly Thread-Confined <see cref="RuleTelemetrySnapshot"/>,
/// atomic single-buffer ANSI output, and guaranteed cursor restoration via <see cref="IDisposable"/> (Context 6 adapter).
/// </summary>
public sealed class ConsoleBattleSpectator : IDisposable
{
    private const int GridWidth = 56;
    private const int GridHeight = 11;
    private const int MinDisplayWidth = 60;

    private static readonly ImmutableArray<char> HeadingGlyphs = ['→', '↗', '↑', '↖', '←', '↙', '↓', '↘'];
    private static readonly ImmutableArray<string> DirectionShort = ["E", "NE", "N", "NW", "W", "SW", "S", "SE"];
    private static readonly ImmutableArray<string> AnsiForegroundByStyle =
    [
        "\x1b[38;2;38;54;86m",    // GridDot
        "\x1b[38;2;56;82;124m",   // GridCross
        "\x1b[38;2;249;115;22m",  // Meteorite
        "\x1b[1;38;2;52;211;153m",// Refueler
        "\x1b[1;38;2;125;211;252m",// FriendlyMissile
        "\x1b[1;38;2;251;191;36m", // EnemyMissile
        "\x1b[1;38;2;56;189;248m", // FriendlyShip
        "\x1b[1;38;2;251;113;133m",// EnemyShip
        "\x1b[38;2;185;28;28m",    // DestroyedShip
        "\x1b[1;38;2;255;255;255m",// HitFlash
    ];

    private readonly TextWriter _output;
    private readonly bool _interactiveInPlace;
    private bool _screenInitialized;
    private bool _cursorHidden;
    private int _lastWindowWidth = -1;
    private int _lastWindowHeight = -1;
    private bool? _vtEnabled;

    public ConsoleBattleSpectator(
        TextWriter? output = null,
        bool clearBeforeRender = false)
    {
        _output = output ?? Console.Out;
        _interactiveInPlace = clearBeforeRender;
    }

    public void ResetScreen()
    {
        _screenInitialized = false;
    }

    public static string RenderFrameToString(BattleSpectatorFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        RuleTelemetrySnapshot? ruleSnap = frame.RuleBundle?.CaptureLatestSnapshot();
        (char[,] grid, RadarCellStyle[,] _) = BuildGrid(frame, ruleSnap);
        return FormatPlainText(frame, grid, ruleSnap);
    }

    public void RenderFrame(BattleSpectatorFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (_interactiveInPlace && !Console.IsOutputRedirected)
        {
            if (EnsureVirtualTerminalReady())
            {
                RenderAtomicAnsiFrame(frame);
            }
            else
            {
                RenderFallbackInPlaceFrame(frame);
            }

            return;
        }

        string rendered = RenderFrameToString(frame);
        _output.Write(rendered);
        _output.Flush();
    }

    public void Dispose()
    {
        if (!_cursorHidden || Console.IsOutputRedirected)
        {
            return;
        }

        _cursorHidden = false;
        if (_vtEnabled == true)
        {
            _output.Write("\x1b[?25h\x1b[0m");
            _output.Flush();
        }
        else
        {
            try
            {
                Console.CursorVisible = true;
            }
            catch (IOException)
            {
                // Ignore unsupported console cursor calls.
            }
        }
    }

    private static (char[,] Grid, RadarCellStyle[,] Styles) BuildGrid(
        BattleSpectatorFrame frame,
        RuleTelemetrySnapshot? ruleSnap)
    {
        char[,] grid = new char[GridHeight, GridWidth];
        RadarCellStyle[,] styles = new RadarCellStyle[GridHeight, GridWidth];
        for (int y = 0; y < GridHeight; y++)
        {
            for (int x = 0; x < GridWidth; x++)
            {
                bool minorCross = (x % 7 == 0) && (y % 3 == 0);
                grid[y, x] = minorCross ? '+' : '.';
                styles[y, x] = minorCross ? RadarCellStyle.GridCross : RadarCellStyle.GridDot;
            }
        }

        SectorBounds bounds = frame.Radar.SectorBounds;

        if (ruleSnap is not null)
        {
            for (int i = 0; i < ruleSnap.Hazards.ActiveMeteorites.Count; i++)
            {
                MeteoriteTelemetry meteor = ruleSnap.Hazards.ActiveMeteorites[i];
                Plot(grid, styles, bounds, meteor.Position, 'O', RadarCellStyle.Meteorite);
            }

            for (int i = 0; i < ruleSnap.Refuelers.Refuelers.Count; i++)
            {
                RefuelerTelemetry unit = ruleSnap.Refuelers.Refuelers[i];
                Plot(grid, styles, bounds, unit.Position, 'R', RadarCellStyle.Refueler);
            }
        }

        for (int i = 0; i < frame.Radar.ActiveMissiles.Count; i++)
        {
            MissileTelemetry missile = frame.Radar.ActiveMissiles[i];
            if (missile.IsActive)
            {
                bool isFirstFleet = frame.Radar.Fleets.Count > 0 && missile.OwnerFleetId == frame.Radar.Fleets[0].FleetId;
                Plot(
                    grid,
                    styles,
                    bounds,
                    missile.Position,
                    '*',
                    isFirstFleet ? RadarCellStyle.FriendlyMissile : RadarCellStyle.EnemyMissile);
            }
        }

        HashSet<ShipId> damagedShips = [];
        for (int i = 0; i < frame.TickEvents.Count; i++)
        {
            if (frame.TickEvents[i] is ShipDamagedEvent damaged)
            {
                _ = damagedShips.Add(damaged.ShipId);
            }
        }

        for (int f = 0; f < frame.Radar.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot fleet = frame.Radar.Fleets[f];
            RadarCellStyle baseStyle = f == 0 ? RadarCellStyle.FriendlyShip : RadarCellStyle.EnemyShip;
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                ShipTelemetry ship = fleet.Ships[s];
                if (ship.Status != ShipStatus.Alive)
                {
                    Plot(grid, styles, bounds, ship.Position, 'X', RadarCellStyle.DestroyedShip);
                    continue;
                }

                int glyphIdx = MapDirectionToGlyphIndex(ship.Heading);
                bool wasHit = damagedShips.Contains(ship.Id);
                char marker = wasHit ? '#' : HeadingGlyphs[glyphIdx];
                Plot(grid, styles, bounds, ship.Position, marker, wasHit ? RadarCellStyle.HitFlash : baseStyle);
            }
        }

        return (grid, styles);
    }

    private void RenderAtomicAnsiFrame(BattleSpectatorFrame frame)
    {
        RuleTelemetrySnapshot? ruleSnap = frame.RuleBundle?.CaptureLatestSnapshot();
        (char[,] grid, RadarCellStyle[,] styles) = BuildGrid(frame, ruleSnap);

        bool needInitialClear = CheckWindowChangeOrFirstFrame();
        int maxCols = GetSafeColumnCap();
        string borderBar = new('=', GridWidth);

        StringBuilder sb = new(4096);
        _ = sb.Append("\x1b[?25l");
        _cursorHidden = true;

        if (needInitialClear)
        {
            _ = sb.Append("\x1b[2J");
        }

        _ = sb.Append("\x1b[H");

        // Line 1: Compact Header
        string header = TruncateToWidth(
            string.Create(
                CultureInfo.InvariantCulture,
                $" SPACE BATTLE | Tick {frame.Radar.TickNumber,3} | {frame.Radar.Status,-9} | {frame.WorkerId} (T#{frame.ThreadId}, Gen {frame.MigrationGeneration})"),
            maxCols);
        _ = sb.Append("\x1b[1;38;2;56;189;248m").Append(header).Append("\x1b[0m\x1b[K\r\n");

        // Line 2: Banner
        _ = sb.Append("\x1b[38;2;253;224;71m > ")
            .Append(TruncateToWidth(frame.StatusBanner, maxCols - 4))
            .Append("\x1b[0m\x1b[K\r\n");

        // Lines 3..15: 11-row Radar Grid + Top/Bottom borders (13 lines)
        _ = sb.Append("\x1b[38;2;45;75;115m +").Append(borderBar).Append("+\x1b[0m\x1b[K\r\n");
        for (int y = 0; y < GridHeight; y++)
        {
            _ = sb.Append("\x1b[38;2;45;75;115m |\x1b[48;2;8;14;30m");
            RadarCellStyle activeStyle = styles[y, 0];
            _ = sb.Append(AnsiForegroundByStyle[(int)activeStyle]);

            for (int x = 0; x < GridWidth; x++)
            {
                RadarCellStyle cellStyle = styles[y, x];
                if (cellStyle != activeStyle)
                {
                    activeStyle = cellStyle;
                    _ = sb.Append(AnsiForegroundByStyle[(int)activeStyle]);
                }

                _ = sb.Append(grid[y, x]);
            }

            _ = sb.Append("\x1b[0;38;2;45;75;115m|\x1b[0m\x1b[K\r\n");
        }

        _ = sb.Append("\x1b[38;2;45;75;115m +").Append(borderBar).Append("+\x1b[0m\x1b[K\r\n");

        // Line 16: Compact Legend
        _ = sb.Append(" \x1b[1;38;2;56;189;248m[>]F1\x1b[0m \x1b[1;38;2;251;113;133m[<]F2\x1b[0m ")
            .Append("\x1b[38;2;250;204;21m[*]Rkt\x1b[0m \x1b[38;2;249;115;22m[O]Met\x1b[0m ")
            .Append("\x1b[38;2;52;211;153m[R]Ref\x1b[0m \x1b[1;38;2;255;255;255m[#]Hit\x1b[0m\x1b[K\r\n");

        // Lines 17..18: One compact line per fleet (total <= 20 lines even for 2x2 fleets!)
        for (int f = 0; f < frame.Radar.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot fleet = frame.Radar.Fleets[f];
            string playerLabel = frame.PlayerNameResolver is not null
                ? frame.PlayerNameResolver(fleet.PlayerId)
                : fleet.PlayerId.Value.ToString("N")[..8];

            string fleetSummary = BuildCompactFleetLine(f + 1, playerLabel, fleet, ruleSnap);
            string rgb = f == 0 ? "\x1b[38;2;56;189;248m" : "\x1b[38;2;251;113;133m";
            _ = sb.Append(rgb).Append(TruncateToWidth(fleetSummary, maxCols)).Append("\x1b[0m\x1b[K\r\n");
        }

        // Line 19: RuleBus env summary (if active) + optional recent log entry when ShowRuleLog is enabled
        if (ruleSnap is not null)
        {
            string envLine = TruncateToWidth(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $" RuleBus: Met={ruleSnap.Hazards.ActiveHazardCount} RefTx={ruleSnap.Refuelers.TotalCompletedTransfers} Log={ruleSnap.TotalRuleLogEntries}"),
                maxCols);
            _ = sb.Append("\x1b[38;2;148;163;184m").Append(envLine).Append("\x1b[0m\x1b[K\r\n");

            if (frame.ShowRuleLog && ruleSnap.RecentRuleLogs.Count > 0)
            {
                RuleExecutionLogEntry lastLog = ruleSnap.RecentRuleLogs[ruleSnap.RecentRuleLogs.Count - 1];
                string logLine = TruncateToWidth(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $" Log: T{lastLog.TickNumber} [{lastLog.RuleId.Value}] {lastLog.Outcome} {lastLog.Detail}"),
                    maxCols);
                _ = sb.Append("\x1b[38;2;100;116;139m").Append(logLine).Append("\x1b[0m\x1b[K\r\n");
            }
        }

        // Line 20: Single-line Controls (no trailing newline to avoid bottom-row scroll!)
        string hint = TruncateToWidth($" {ResolveControlsHint(frame)}", maxCols);
        _ = sb.Append("\x1b[1;38;2;226;232;240m").Append(hint).Append("\x1b[0m\x1b[K\x1b[J");

        _output.Write(sb.ToString());
        _output.Flush();
    }

    private void RenderFallbackInPlaceFrame(BattleSpectatorFrame frame)
    {
        RuleTelemetrySnapshot? ruleSnap = frame.RuleBundle?.CaptureLatestSnapshot();
        (char[,] grid, RadarCellStyle[,] _) = BuildGrid(frame, ruleSnap);

        try
        {
            if (CheckWindowChangeOrFirstFrame())
            {
                Console.Clear();
            }
            else
            {
                Console.SetCursorPosition(0, 0);
            }
        }
        catch (IOException)
        {
            // Ignore.
        }

        string formatted = FormatPlainText(frame, grid, ruleSnap);
        _output.Write(formatted);
        _output.Flush();
    }

    private bool CheckWindowChangeOrFirstFrame()
    {
        try
        {
            int curW = Console.WindowWidth;
            int curH = Console.WindowHeight;
            if (!_screenInitialized || curW != _lastWindowWidth || curH != _lastWindowHeight)
            {
                _screenInitialized = true;
                _lastWindowWidth = curW;
                _lastWindowHeight = curH;
                return true;
            }

            return false;
        }
        catch (IOException)
        {
            bool first = !_screenInitialized;
            _screenInitialized = true;
            return first;
        }
    }

    private bool EnsureVirtualTerminalReady()
    {
        if (_vtEnabled.HasValue)
        {
            return _vtEnabled.Value;
        }

        if (!OperatingSystem.IsWindows())
        {
            _vtEnabled = true;
            return true;
        }

        _vtEnabled = NativeWindowsConsole.TryEnableVirtualTerminal();
        return _vtEnabled.Value;
    }

    private static string BuildCompactFleetLine(
        int fleetNumber,
        string playerLabel,
        FleetTelemetrySnapshot fleet,
        RuleTelemetrySnapshot? ruleSnap)
    {
        int totalShield = 0;
        int maxShield = 0;
        int totalHull = 0;
        int maxHull = 0;
        int totalFuel = 0;
        int totalAmmo = 0;
        string heading = "-";

        for (int i = 0; i < fleet.Ships.Count; i++)
        {
            ShipTelemetry ship = fleet.Ships[i];
            totalShield += ship.Shield.Current;
            maxShield += ship.Shield.Maximum;
            totalHull += ship.Hull.Current;
            maxHull += ship.Hull.Maximum;
            if (i == 0 && ship.Status == ShipStatus.Alive)
            {
                heading = DirectionShort[MapDirectionToGlyphIndex(ship.Heading)];
            }

            if (ruleSnap is not null && ruleSnap.ResourcesByShip.TryGetValue(ship.Id, out ShipResourceSnapshot res))
            {
                totalFuel += res.Fuel;
                totalAmmo += res.Ammo;
            }
        }

        string resPart = ruleSnap is not null
            ? string.Create(CultureInfo.InvariantCulture, $" Fuel:{totalFuel,3} Ammo:{totalAmmo,2}")
            : string.Empty;

        return string.Create(
            CultureInfo.InvariantCulture,
            $" F{fleetNumber}[{playerLabel,-10}] Alive:{fleet.AliveShipCount}/{fleet.TotalShipCount} Dir:{heading,-2} Sh:{totalShield,3}/{maxShield,-3} Hull:{totalHull,3}/{maxHull,-3}{resPart}");
    }

    private static string FormatPlainText(
        BattleSpectatorFrame frame,
        char[,] grid,
        RuleTelemetrySnapshot? ruleSnap)
    {
        StringBuilder sb = new(1536);
        string border = new('=', GridWidth);
        _ = sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"=== SPACE BATTLE | Tick {frame.Radar.TickNumber,3} | {frame.Radar.Status} | {frame.WorkerId} (T#{frame.ThreadId}, Gen {frame.MigrationGeneration}) ==="));

        if (!string.IsNullOrWhiteSpace(frame.StatusBanner))
        {
            _ = sb.Append(" > ").AppendLine(frame.StatusBanner);
        }

        _ = sb.Append('+').Append(border).AppendLine("+");
        for (int y = 0; y < GridHeight; y++)
        {
            _ = sb.Append('|');
            for (int x = 0; x < GridWidth; x++)
            {
                _ = sb.Append(grid[y, x]);
            }

            _ = sb.AppendLine("|");
        }

        _ = sb.Append('+').Append(border).AppendLine("+");
        _ = sb.AppendLine("Legend: ships (> ^ < v), missile (*), meteorite (O), refueler (R), hit (#), destroyed (X)");

        for (int f = 0; f < frame.Radar.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot fleet = frame.Radar.Fleets[f];
            string playerLabel = frame.PlayerNameResolver is not null
                ? frame.PlayerNameResolver(fleet.PlayerId)
                : fleet.PlayerId.Value.ToString("N")[..8];
            _ = sb.AppendLine(BuildCompactFleetLine(f + 1, playerLabel, fleet, ruleSnap));
        }

        if (ruleSnap is not null)
        {
            _ = sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $" RuleBus Env – Meteorites: {ruleSnap.Hazards.ActiveHazardCount} | Refueler Transfers: {ruleSnap.Refuelers.TotalCompletedTransfers} | LogEntries: {ruleSnap.TotalRuleLogEntries}"));

            if (frame.ShowRuleLog && ruleSnap.RecentRuleLogs.Count > 0)
            {
                int start = Math.Max(0, ruleSnap.RecentRuleLogs.Count - 3);
                for (int i = start; i < ruleSnap.RecentRuleLogs.Count; i++)
                {
                    RuleExecutionLogEntry entry = ruleSnap.RecentRuleLogs[i];
                    _ = sb.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  #{entry.SequenceNumber} T{entry.TickNumber} [{entry.RuleId.Value}] {entry.Outcome}: {entry.Detail}"));
                }
            }
        }

        _ = sb.AppendLine(ResolveControlsHint(frame));
        return sb.ToString();
    }

    private static string ResolveControlsHint(BattleSpectatorFrame frame)
    {
        if (!string.IsNullOrWhiteSpace(frame.ControlsHint))
        {
            return frame.ControlsHint;
        }

        return frame.IsPaused
            ? "[PAUSED] [Space] resume | [N] step | [M] migrate | [Q] quit"
            : "[Space] pause | [M] migrate worker-1 <-> worker-2 | [Q] quit";
    }

    private static int GetSafeColumnCap()
    {
        try
        {
            return Math.Max(MinDisplayWidth, Console.WindowWidth - 1);
        }
        catch (IOException)
        {
            return 74;
        }
    }

    private static string TruncateToWidth(string text, int maxLen)
    {
        if (maxLen <= 3 || text.Length <= maxLen)
        {
            return text;
        }

        return text[..(maxLen - 1)] + ".";
    }

    private static void Plot(
        char[,] grid,
        RadarCellStyle[,] styles,
        SectorBounds bounds,
        Vector2D position,
        char symbol,
        RadarCellStyle style)
    {
        double normX = (position.X - bounds.MinX) / Math.Max(bounds.Width, 1e-6);
        double normY = (position.Y - bounds.MinY) / Math.Max(bounds.Height, 1e-6);

        int col = Math.Clamp((int)Math.Round(normX * (GridWidth - 1)), 0, GridWidth - 1);
        int row = Math.Clamp((int)Math.Round((1.0 - normY) * (GridHeight - 1)), 0, GridHeight - 1);
        grid[row, col] = symbol;
        styles[row, col] = style;
    }

    private static int MapDirectionToGlyphIndex(DiscreteAngle heading)
    {
        double scaled = ((double)heading.Direction / heading.DirectionsNumber) * 8.0;
        int idx = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        return ((idx % 8) + 8) % 8;
    }

    private enum RadarCellStyle
    {
        GridDot = 0,
        GridCross = 1,
        Meteorite = 2,
        Refueler = 3,
        FriendlyMissile = 4,
        EnemyMissile = 5,
        FriendlyShip = 6,
        EnemyShip = 7,
        DestroyedShip = 8,
        HitFlash = 9,
    }

    private static class NativeWindowsConsole
    {
        private const int StdOutputHandle = -11;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

        internal static bool TryEnableVirtualTerminal()
        {
            nint handle = GetStdHandle(StdOutputHandle);
            if (handle == IntPtr.Zero || handle == new nint(-1))
            {
                return false;
            }

            if (!GetConsoleMode(handle, out uint mode))
            {
                return false;
            }

            if ((mode & EnableVirtualTerminalProcessing) != 0)
            {
                return true;
            }

            return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }

        [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "One-time Windows console VT enablement inside host presentation adapter.")]
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint GetStdHandle(int nStdHandle);

        [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "One-time Windows console VT enablement inside host presentation adapter.")]
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetConsoleMode(nint hConsoleHandle, out uint lpMode);

        [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "One-time Windows console VT enablement inside host presentation adapter.")]
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetConsoleMode(nint hConsoleHandle, uint dwMode);
    }
}
