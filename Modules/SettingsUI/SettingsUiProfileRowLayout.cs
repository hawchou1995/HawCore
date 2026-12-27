using System;

namespace HawCore.SettingsUI;

/// <summary>Compact, measurement-free profile row. Relative rectangles never overlap.</summary>
internal readonly record struct SettingsUiProfileRowLayout(
    SettingsUiRect Title, SettingsUiRect Metadata, SettingsUiRect Value, SettingsUiRect Badge)
{
    internal static SettingsUiProfileRowLayout Create(float width, bool hasMetadata, bool hasValue, string badge)
    {
        var row = new SettingsUiRect(0f, 0f, Math.Max(0f, width), SettingsUiCompactLayout.RowHeight);
        var left = SettingsUiCompactLayout.TitleRect(row);
        var right = SettingsUiCompactLayout.ValueRect(row);
        // If a narrow search row carries both a value and an action, reserve space for both
        // before allocating metadata. At normal widths the ordinary compact split is unchanged.
        if (hasValue && !string.IsNullOrEmpty(badge))
        {
            float minimumRight = badge == SettingsUiCompactLayout.ChoiceIndicator ? 54f : 80f;
            float expand = Math.Min(Math.Max(0f, minimumRight - right.width),
                Math.Max(0f, left.width - SettingsUiCompactLayout.MinTitleWidth));
            left = new SettingsUiRect(left.x, left.y, left.width - expand, left.height);
            right = new SettingsUiRect(right.x - expand, right.y, right.width + expand, right.height);
        }
        float metadataGap = hasMetadata ? Math.Min(10f, left.width * .10f) : 0f;
        float titleWidth = hasMetadata ? (left.width - metadataGap) * .55f : left.width;
        var title = new SettingsUiRect(left.x, left.y, titleWidth, row.height);
        var metadata = new SettingsUiRect(title.xMax + metadataGap, left.y,
            hasMetadata ? Math.Max(0f, left.width - titleWidth - metadataGap) : 0f, row.height);

        float badgeWidth = 0f;
        if (!string.IsNullOrEmpty(badge))
            badgeWidth = !hasValue ? right.width : badge == SettingsUiCompactLayout.ChoiceIndicator
                ? Math.Min(SettingsUiCompactLayout.ChevronWidth, right.width)
                : Math.Min(right.width, Math.Max(42f, Math.Min(72f, right.width * .38f)));
        float valueGap = badgeWidth > 0f && hasValue ? Math.Min(6f, Math.Max(0f, right.width - badgeWidth)) : 0f;
        var value = new SettingsUiRect(right.x, right.y,
            hasValue ? Math.Max(0f, right.width - badgeWidth - valueGap) : 0f, row.height);
        var action = new SettingsUiRect(right.xMax - badgeWidth, right.y, badgeWidth, row.height);
        return new SettingsUiProfileRowLayout(title, metadata, value, action);
    }

    internal static SettingsUiRect Offset(SettingsUiRect row, SettingsUiRect part)
        => new(row.x + part.x, row.y + part.y, part.width, part.height);

    // Only actual profile settings have help; plugin/file summaries are not descriptions.
    internal static string Help(SettingsUiItem item)
        => item.Kind == SettingsUiItemKind.ProfileRow ? item.ProfileEntry?.Description ?? string.Empty :
           item.Kind == SettingsUiItemKind.ProfileSearchHit ? item.ProfileHit?.Entry?.Description ?? string.Empty : string.Empty;

    internal static bool TryTooltipTitle(SettingsUiItem item, out SettingsUiRect title)
    {
        title = default;
        if (string.IsNullOrWhiteSpace(Help(item))) return false;
        title = Offset(item.Rect, item.ProfileRowLayout.Title);
        return title.width > 0f && title.height > 0f;
    }
}
