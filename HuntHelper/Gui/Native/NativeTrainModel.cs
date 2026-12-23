using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Gui.Native;

// Immutable UI snapshots cross from the ImGui/model tick to the native framework tick.
// Native event handlers only enqueue commands; they never mutate train storage.
internal sealed record NativeTrainTab(uint Id, string Text, bool Selected);
internal enum HuntRecordIcon { None, Sonar, Nest }
internal sealed record NativeTrainRow(string Key, uint Territory, uint Instance, string Map, string Name,
    bool Missing, bool Dead, bool Selected, bool CanTeleport, bool CanMove, string MoveReason, string Tooltip,
    string TeleportTooltip = "", uint WorldId = 0, string WorldName = "",
    bool IsLeaderCurrent = false, string Trigger = "", bool TravelTarget = false,
    HuntRecordIcon OriginIcon = HuntRecordIcon.None, HuntRecordIcon UpdateIcon = HuntRecordIcon.None,
    bool UseRiftMacro = false);
internal sealed record TrainLeaderView(bool Enabled, string CurrentKey, string Current, string Next,
    string Clock, string Countdown, string Progress, bool CanUndo, string Feedback, bool CanReport,
    bool CanNext = false, string CurrentTrigger = "", string NextTrigger = "", string RoutePreview = "", bool StartsCountdown = false,
    bool CanThank = false, string ReportPreview = "", string NextPreview = "", string ThanksPreview = "", string CurrentCallPreview = "",
    int CurrentStation = 0, int TotalStations = 0, int CompletedStations = 0, string CurrentCoordsPreview = "")
{
    internal const string CurrentCall = HuntHelper.Utilities.HuntPointMacroSettings.DefaultCurrentCall;
}
internal sealed record NativeTrainGroup(uint WorldId, string Title, IReadOnlyList<NativeTrainRow> Rows);
internal sealed record NativeTrainSnapshot(bool Visible, string Rank, uint World, string CurrentWorld, string NearbyPlayersText,
    bool Recording, bool Patrol, bool Moving, string Status,
    IReadOnlyList<NativeTrainTab> Worlds, IReadOnlyList<NativeTrainTab> Versions, IReadOnlyList<NativeTrainRow> Rows,
    NativeClearSnapshot? Clear = null, bool AllWorlds = false, TrainLeaderView? Leader = null, bool Verifying = false,
    string RecordingSummary = "", string QueueEstimateText = "",
    string AllFilterLabel = "全部", IReadOnlyList<NativeTrainTab>? SAllFilters = null)
{
    internal uint? SelectedVersion => Versions.FirstOrDefault(tab => tab.Selected)?.Id;
    internal bool InlineWorlds => AllWorlds && Rank == "S";
    internal IReadOnlyList<NativeTrainGroup> DisplayGroups => AllWorlds && !InlineWorlds
        ? Rows.GroupBy(row => row.WorldId)
            .Select(server => new NativeTrainGroup(server.Key, server.First().WorldName, server.ToList())).ToList()
        : new[] { new NativeTrainGroup(World, "", Rows) };

    internal bool CanDrop(NativeTrainRow source, NativeTrainRow target) =>
        !source.Missing && !target.Missing && (InlineWorlds || source.WorldId == target.WorldId);

    internal bool SameRowOrder(NativeTrainSnapshot other) =>
        Visible && other.Visible && World == other.World && SelectedVersion == other.SelectedVersion &&
        AllWorlds == other.AllWorlds && Rows.Count == other.Rows.Count &&
        Rows.Select(row => row.Key).SequenceEqual(other.Rows.Select(row => row.Key));

    internal bool ContentEquals(NativeTrainSnapshot? other) =>
        other != null &&
        Visible == other.Visible &&
        Rank == other.Rank &&
        World == other.World &&
        CurrentWorld == other.CurrentWorld &&
        NearbyPlayersText == other.NearbyPlayersText &&
        Recording == other.Recording &&
        Patrol == other.Patrol &&
        Moving == other.Moving &&
        Status == other.Status &&
        AllWorlds == other.AllWorlds &&
        Verifying == other.Verifying &&
        RecordingSummary == other.RecordingSummary &&
        QueueEstimateText == other.QueueEstimateText &&
        AllFilterLabel == other.AllFilterLabel &&
        ((SAllFilters == null && other.SAllFilters == null) ||
            (SAllFilters != null && other.SAllFilters != null && SAllFilters.SequenceEqual(other.SAllFilters))) &&
        Clear == other.Clear &&
        Leader == other.Leader &&
        Worlds.SequenceEqual(other.Worlds) &&
        Versions.SequenceEqual(other.Versions) &&
        Rows.SequenceEqual(other.Rows);
}

internal enum NativeTrainAction
{
    Close, Finder, Recording, Macros, OtherRank, World,
    // Preserve the IDs stored by the compact toolbar (6 and 8 were retired shortcuts).
    Version = 7,
    Select = 9, Map, Teleport, Move, Coordinates, Dead, Import, Export, Backups, Settings,
    ClearDead, Revive, Clear, ReorderRow, ReorderWorld, ReorderVersion,
    SelectOnly, RowUp, RowDown, RemoveRow, ShiftWorld, DeleteWorld, ShiftVersion, ClearVersion,
    ClearAll, ConfirmClear, CancelClear, ToggleHuntMap, AllWorlds, StopMovement, NarrowRift,
    LeaderToggle, LeaderTime, LeaderCopy, LeaderCall, LeaderReport, LeaderNext, LeaderAdvance, LeaderThank, LeaderUndo,
    EditTrigger,
    ThankTrigger,
    AllFilter,
    LeaderCoords,
    SwitchLegacy,
    ToggleQuickBar,
}

internal sealed record NativeClearSnapshot(string Token, string Rank, string Scope, int Count, int WorldCount, bool AllWorlds);

internal sealed record NativeTrainRequest(NativeTrainAction Action, uint World = 0, string Key = "", string Target = "", bool Value = false, uint? VersionTab = null);
