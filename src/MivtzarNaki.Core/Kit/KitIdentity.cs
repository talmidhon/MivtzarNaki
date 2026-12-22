#nullable enable
using System;

namespace Talmidhon.Kit;

/// <summary>נוצר מ-kit.json. לא עורכים כאן.</summary>
public static class KitIdentity
{
    public static KitApp For(Version version) => new("MivtzarNaki", "talmidhon/MivtzarNaki", "MivtzarNaki.exe", version);
}
