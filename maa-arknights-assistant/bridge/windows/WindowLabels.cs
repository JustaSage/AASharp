// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
using System;
using System.Text.RegularExpressions;

namespace AASharp;

// Text formatting only. The WPF and tray bindings live in MaaGuiAdapter.
internal static class WindowLabels
{
    const string Brand = "with AA#";
    const string TitleBrand = "MAA " + Brand;
    const string LegacyMarker = "(已注入)";

    internal static bool BrandedTitle(object? value) => value is string s &&
        (s==TitleBrand || s.StartsWith(TitleBrand+" ",StringComparison.Ordinal));
    internal static bool BrandedTray(object? value) => value is string s &&
        (s==Brand || s.EndsWith(" "+Brand,StringComparison.Ordinal));
    static string WithoutLegacyMarker(string value) {
        while (value.EndsWith(LegacyMarker,StringComparison.Ordinal))
            value=value[..^LegacyMarker.Length].TrimEnd();
        return value;
    }
    internal static string FormatTitle(string value) {
        value=WithoutLegacyMarker(value);
        if (BrandedTitle(value)) return value;
        // Upstream builds "[custom prefix - ]MAA (profile) - version - device ...".
        // Move a custom prefix after our heading, preserving all the remaining fields.
        var title=Regex.Match(value,@"^(?:(.+?) - )?MAA(?= |$)");
        if (title.Success)
            return TitleBrand+(title.Groups[1].Success ? " - "+title.Groups[1].Value : "")+value[title.Length..];
        return value.Length==0 ? TitleBrand : TitleBrand+" "+value;
    }
    internal static string FormatTray(string value) {
        value=WithoutLegacyMarker(value);
        return BrandedTray(value) ? value : value.Length==0 ? Brand : value+" "+Brand;
    }
}
