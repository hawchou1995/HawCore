namespace TeamModVersions;

internal enum PanelLineKind { Header, Row, Hint }

internal readonly record struct PanelLine(PanelLineKind Kind, ModRow? Row, string Text);

/// <summary>HawCore-specific view: only confirmed transmitted lists create columns; unknown
/// peers contribute to the summary and never create row cells. Versions first, then confirmed
/// list-presence differences; consistent and unresolved details only in the full view.</summary>
internal sealed class PanelModel
{
    internal const float RowHeight = 28f;
    internal const string FilterHintPrefix = "差异 0：全部 ";
    internal static readonly PanelModel Blank = new(Array.Empty<PlayerColumn>(),
        new(Array.Empty<ModRow>(), Array.Empty<ModRow>()), Array.Empty<PanelLine>(), false, false, false, false, string.Empty);

    private PanelModel(PlayerColumn[] columns, ModSections sections, PanelLine[] lines,
        bool solo, bool showAll, bool collectionEmpty, bool filterEmpty, string status)
    {
        Columns = columns;
        Sections = sections;
        Lines = lines;
        Solo = solo;
        ShowAll = showAll;
        CollectionEmpty = collectionEmpty;
        FilterEmpty = filterEmpty;
        Status = status;
    }

    internal PlayerColumn[] Columns { get; }
    internal ModSections Sections { get; }
    internal PanelLine[] Lines { get; }
    /// <summary>只有一个真人：不做队友比较，直接列本机清单。</summary>
    internal bool Solo { get; }
    /// <summary>本次视图是否包含“版本一致”的行（配置开关或会话内切换的结果）。</summary>
    internal bool ShowAll { get; }
    /// <summary>采集为空：所有列加起来一个插件都没有。</summary>
    internal bool CollectionEmpty { get; }
    /// <summary>筛选为空：有一致项，但当前视图把它们隐藏了。</summary>
    internal bool FilterEmpty { get; }
    internal string Status { get; }
    internal int Rows => Sections.Differences.Length + Sections.Matches.Length + Sections.Unverified.Length + Sections.Singles.Length;

    internal static PanelModel Create(PlayerColumn[] columns, bool showMatches, bool rosterConfirmed, string? notice, bool syncError)
    {
        var synced=Matrix.ConfirmedColumns(columns);
        bool solo=columns.Length<=1;
        bool showAll=solo||showMatches;
        var full=Matrix.Build(columns,showMatches:true,rosterConfirmed);
        int collected=full.Differences.Length+full.Matches.Length+full.Unverified.Length+full.Singles.Length;
        bool collectionEmpty=collected==0;
        int ready=synced.Length, unknown=Math.Max(0,columns.Length-ready);
        var lines=new List<PanelLine>();
        ModSections sections=full;
        void AddGroup(string caption,IEnumerable<ModRow> rows)
        {
            var array=rows.ToArray();
            lines.Add(new(PanelLineKind.Header,null,$"{caption} · {array.Length}"));
            foreach(var row in array)lines.Add(new(PanelLineKind.Row,row,row.Name));
        }

        if(solo)
        {
            lines.Add(new(PanelLineKind.Header,null,$"本机已加载的 BepInEx 插件 · {collected}"));
            if(collectionEmpty)lines.Add(new(PanelLineKind.Hint,null,LocalEmptyHint(synced)));
            foreach(var row in full.Differences.Concat(full.Matches).Concat(full.Unverified).Concat(full.Singles))
                lines.Add(new(PanelLineKind.Row,row,row.Name));
        }
        else
        {
            var version=full.Differences.Where(r=>r.VersionConflict).ToArray();
            var presence=full.Differences.Where(r=>!r.VersionConflict&&r.PresenceConflict).ToArray();
            if(ready>=2)
                AddGroup(version.Any(r=>r.PresenceConflict)?"版本差异（含清单缺失）":"版本差异",version);
            if(ready>=2)AddGroup("加载清单差异",presence);
            if(collectionEmpty)
                lines.Add(new(PanelLineKind.Hint,null,SyncEmptyHint(ready)));
            else if(ready<2)
                lines.Add(new(PanelLineKind.Hint,null,"至少两份确认清单才可比较；按 F 查看已同步的明细。"));
            else if(full.Differences.Length==0)
                lines.Add(new(PanelLineKind.Hint,null,showAll
                    ?"已同步清单范围暂无已确认差异；未同步队友不在结论内。"
                    :"已同步清单范围暂无已确认差异。按 F 查看全量已同步明细。"));
            if(showAll)
            {
                if(full.Matches.Length>0)AddGroup("已同步版本一致",full.Matches);
                if(full.Unverified.Length>0)AddGroup("版本未知（不可确认一致）",full.Unverified);
                if(full.Singles.Length>0)AddGroup("仅一份同步清单（不比较）",full.Singles);
            }
            else sections=new ModSections(full.Differences,Array.Empty<ModRow>());
        }
        bool filterEmpty=!solo&&!showAll&&full.Differences.Length==0&&!collectionEmpty;
        string status;
        if(syncError)status="同步暂不可用，请稍后重试。";
        else if(solo)
            status=$"已同步 {ready}/{columns.Length} 人 · 本机 {collected} 个插件 · 不比较";
        else
            status=$"已同步 {ready}/{columns.Length} 人 · 未同步/未确认 {unknown} 人（不参与比较）"+
                (rosterConfirmed?"":" · 名单尚未完整确认");
        if(!string.IsNullOrWhiteSpace(notice)&&!syncError)status+=" · "+notice;
        return new PanelModel(synced,sections,lines.ToArray(),solo,showAll,collectionEmpty,filterEmpty,status);
    }
    internal static PanelModel Failure()
        => new(Array.Empty<PlayerColumn>(), new ModSections(Array.Empty<ModRow>(), Array.Empty<ModRow>()),
            new[] { new PanelLine(PanelLineKind.Hint, null, "读取大厅模组清单失败，正在重试。") },
            false, false, true, false, "同步暂不可用，正在重试。");

    private static string LocalEmptyHint(PlayerColumn[] columns)
        => columns.Length == 0 || columns[0].Mods is null
            ? "读不到本机 BepInEx 插件列表（采集为空）。"
            : "本机没有已加载的 BepInEx 插件（采集为空）。";

    private static string SyncEmptyHint(int ready)
        => ready == 0
            ? "还没有可用的插件清单（采集为空），请等队友同步或检查本机 BepInEx 插件。"
            : "已同步的人的清单里没有任何插件（采集为空）。";

    internal float ContentHeight => Lines.Length * RowHeight;

    internal float MaxScroll(float viewport) => Math.Max(0f, ContentHeight - Math.Max(0f, viewport));

    internal float Scroll(float current, float delta, float viewport)
        => Math.Clamp(current + delta, 0f, MaxScroll(viewport));

    internal float PageStep(float viewport) => Math.Max(RowHeight, viewport - RowHeight);

    /// <summary>滚动到某个位置时，第一行可见行的下标。</summary>
    internal int FirstVisible(float scroll)
        => Lines.Length == 0 ? 0 : Math.Clamp((int)MathF.Floor(Math.Max(0f, scroll) / RowHeight), 0, Lines.Length - 1);

    /// <summary>滚动到最底时，最后一行必须可见（用于证明“翻到底”可达）。</summary>
    internal int LastVisible(float scroll, float viewport)
    {
        if (Lines.Length == 0) return -1;
        int count = Math.Max(1, (int)MathF.Ceiling(Math.Max(0f, viewport) / RowHeight) + 1);
        return Math.Min(Lines.Length - 1, FirstVisible(scroll) + count);
    }
}
