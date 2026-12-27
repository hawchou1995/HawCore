namespace TeamModVersions;

public sealed record ConflictPanelLine(bool IsHeader, bool IsHint, bool IsRow, string Text, ModRow? Row);

public sealed record ConflictPanelSnapshot(
    ConflictPanelLine[] Lines,
    ModRow[] DifferenceRows,
    ModRow[] MatchRows,
    PlayerColumn[] Columns,
    bool Solo,
    bool ShowAll,
    bool CollectionEmpty,
    bool FilterEmpty,
    string Status)
{
    public ModRow[] UnverifiedRows {get;init;}=Array.Empty<ModRow>();
    public ModRow[] SingleRows {get;init;}=Array.Empty<ModRow>();
}

/// <summary>把真实的 PanelModel 视图模型映射为公开只读快照，供 HawCore.Tests/Conflict 驱动。</summary>
public static class ConflictPanelView
{
    public static ConflictPanelSnapshot Create(
        PlayerColumn[] columns, bool showMatches, bool rosterConfirmed, string? notice = null, bool syncError = false)
    {
        var model = PanelModel.Create(columns, showMatches, rosterConfirmed, notice, syncError);
        var lines = model.Lines.Select(line => new ConflictPanelLine(
            line.Kind == PanelLineKind.Header,
            line.Kind == PanelLineKind.Hint,
            line.Kind == PanelLineKind.Row,
            line.Text,
            line.Row)).ToArray();
        return new ConflictPanelSnapshot(
            lines,
            model.Sections.Differences,
            model.Sections.Matches,
            model.Columns,
            model.Solo,
            model.ShowAll,
            model.CollectionEmpty,
            model.FilterEmpty,
            model.Status) { UnverifiedRows=model.Sections.Unverified, SingleRows=model.Sections.Singles };
    }
}
