using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.Core.Catalog;

/// <summary>What a mod file mainly contains, derived from its resources.</summary>
public enum ContentCategory
{
    Other,
    Cas,
    Objects,
    Build,
    Gameplay,
    Script,
    Sliders,
    Poses,
    /// <summary>Only textures/meshes and no catalog entry of its own - almost always a default replacement.</summary>
    AssetsOnly
}

/// <summary>Create-a-Sim area of a CAS file (from the body type of its CAS parts).</summary>
public enum CasCategory
{
    None,
    Hair,
    Clothing,
    Shoes,
    Accessories,
    Makeup,
    EyesBrows,
    Skin,
    Tattoos,
    Nails,
    SkinTone
}

public static class ContentCategories
{
    /// <summary>Maps a CASP body type (measured on real CC, see <see cref="CasPartReader"/>) to its area.</summary>
    public static CasCategory FromBodyType(int bodyType) => bodyType switch
    {
        2 or 28 => CasCategory.Hair,                  // hair, facial hair
        5 or 6 or 7 or 36 or 42 => CasCategory.Clothing, // full body, top, bottom, socks, tights
        8 => CasCategory.Shoes,
        1 or (>= 9 and <= 27) => CasCategory.Accessories, // hats, earrings, glasses, necklaces, gloves, bracelets, piercings, rings
        29 or 30 or 31 or 32 or 33 or 37 => CasCategory.Makeup, // lipstick, eyeshadow, eyeliner, blush, face paint, lashes
        34 or 35 => CasCategory.EyesBrows,
        >= 44 and <= 57 => CasCategory.Tattoos,
        73 or 74 => CasCategory.Nails,
        _ => CasCategory.Skin                         // head, teeth, skin details, overlays …
    };

    /// <summary>German labels (also used as folder names when sorting).</summary>
    public static string Label(ContentCategory category) => category switch
    {
        ContentCategory.Cas => L.T("CAS"),
        ContentCategory.Objects => L.T("Objects"),
        ContentCategory.Build => L.T("Build items"),
        ContentCategory.Gameplay => L.T("Gameplay"),
        ContentCategory.Script => L.T("Script mods"),
        ContentCategory.Sliders => L.T("Sliders & presets"),
        ContentCategory.Poses => L.T("Poses & animations"),
        ContentCategory.AssetsOnly => L.T("Replacement textures"),
        _ => L.T("Other")
    };

    public static string Label(CasCategory category) => category switch
    {
        CasCategory.Hair => L.T("Hair"),
        CasCategory.Clothing => L.T("Clothing"),
        CasCategory.Shoes => L.T("Shoes"),
        CasCategory.Accessories => L.T("Accessories"),
        CasCategory.Makeup => L.T("Makeup"),
        CasCategory.EyesBrows => L.T("Eyes & brows"),
        CasCategory.Skin => L.T("Skin & details"),
        CasCategory.Tattoos => L.T("Tattoos"),
        CasCategory.Nails => L.T("Nails"),
        CasCategory.SkinTone => L.T("Skin tones"),
        _ => string.Empty
    };

    public static string Label(ContentCategory category, CasCategory cas) =>
        category == ContentCategory.Cas && cas != CasCategory.None ? L.F("CAS · {0}", Label(cas)) : Label(category);

    /// <summary>Human-readable age list from CASP age flags, e.g. "Teen–Senior".</summary>
    public static string AgeLabel(uint ageGender)
    {
        var ages = new List<string>();
        if ((ageGender & CasPartInfo.AgeInfant) != 0) ages.Add(L.T("Infant"));
        if ((ageGender & CasPartInfo.AgeToddler) != 0) ages.Add(L.T("Toddler"));
        if ((ageGender & CasPartInfo.AgeChild) != 0) ages.Add(L.T("Child"));
        if ((ageGender & CasPartInfo.AgeTeen) != 0) ages.Add(L.T("Teens"));
        if ((ageGender & CasPartInfo.AgeYoungAdult) != 0) ages.Add(L.T("Young adults"));
        if ((ageGender & CasPartInfo.AgeAdult) != 0) ages.Add(L.T("Adults"));
        if ((ageGender & CasPartInfo.AgeElder) != 0) ages.Add(L.T("Elders"));
        return ages.Count switch
        {
            0 => string.Empty,
            1 => ages[0],
            _ when (ageGender & 0x78) == 0x78 && ages.Count == 4 => L.T("Teen to elder"),
            _ => string.Join(", ", ages)
        };
    }

    public static string GenderLabel(uint ageGender) =>
        ((ageGender & CasPartInfo.GenderFemale) != 0, (ageGender & CasPartInfo.GenderMale) != 0) switch
        {
            (true, true) => L.T("Unisex"),
            (true, false) => L.T("Female"),
            (false, true) => L.T("Male"),
            _ => string.Empty
        };
}
