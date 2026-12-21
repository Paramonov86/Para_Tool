using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ParaTool.App.Localization;
using ParaTool.App.Services;
using ParaTool.Core.Artifacts;
using ParaTool.Core.Localization;

namespace ParaTool.App.ViewModels;

/// <summary>
/// In-memory working copy of an artifact. NO auto-save.
/// Changes are only persisted when the user clicks "Save".
/// </summary>
public partial class ArtifactItemVM : ObservableObject
{
    public ArtifactDefinition Artifact { get; }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private WriteableBitmap? _iconBitmap;

    public bool HasIcon => IconBitmap != null;
    partial void OnIconBitmapChanged(WriteableBitmap? value) => OnPropertyChanged(nameof(HasIcon));

    /// <summary>StatId of the source item this was loaded from (for Reset).</summary>
    public string SourceStatId { get; set; } = "";

    /// <summary>Whether this artifact has been saved to disk at least once.</summary>
    public bool IsPersisted { get; set; }

    public IBrush SelectionBackground => IsSelected ? Themes.ThemeBrushes.HoverBg : Brushes.Transparent;
    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(SelectionBackground));

    /// <summary>Reference to parent for editing language.</summary>
    public Func<string>? GetEditingLang { get; set; }

    private string EditLang => GetEditingLang?.Invoke() ?? Loc.Instance.Lang;

    private readonly PropertyChangedEventHandler _langHandler;

    public ArtifactItemVM(ArtifactDefinition artifact)
    {
        Artifact = artifact;
        _langHandler = (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAll);
        Loc.Instance.PropertyChanged += _langHandler;
    }

    public void Detach() => Loc.Instance.PropertyChanged -= _langHandler;

    // === Navigator display ===

    public string DisplayLabel
    {
        get
        {
            var name = GetLocalizedName();
            return !string.IsNullOrEmpty(name) ? name : Artifact.StatId;
        }
    }

    public IBrush RarityColor => GetRarityBrush(Artifact.Rarity);

    public LinearGradientBrush RarityGradient
    {
        get
        {
            var c = GetRarityColor(Artifact.Rarity);
            return new LinearGradientBrush
            {
                StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
                EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(140, c.R, c.G, c.B), 0),
                    new GradientStop(Color.FromArgb(50, c.R, c.G, c.B), 0.5),
                    new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1),
                }
            };
        }
    }

    public LinearGradientBrush RarityGlowBottom
    {
        get
        {
            // Fixed pale violet glow, independent of rarity
            return new LinearGradientBrush
            {
                StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
                EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 108, 92, 231), 0),
                    new GradientStop(Color.FromArgb(0, 108, 92, 231), 0.55),
                    new GradientStop(Color.FromArgb(25, 108, 92, 231), 0.8),
                    new GradientStop(Color.FromArgb(50, 108, 92, 231), 1),
                }
            };
        }
    }

    // === Chip options ===

    public static string[] RarityOptions => ["Common", "Uncommon", "Rare", "VeryRare", "Legendary"];
    public static string[] PoolOptions =>
    [
        "Clothes", "Armor", "Shields", "Hats", "Cloaks",
        "Gloves", "Boots", "Amulets", "Rings",
        "Weapons", "Weapons_1H", "Weapons_2H"
    ];
    public static string[] WeaponPropertyOptions => ParaTool.Core.Schema.BoostMapping.WeaponProperties;
    public static string[] ArmorTypeOptions => ParaTool.Core.Schema.BoostMapping.ArmorTypes;
    public static string[] ArmorTypeLabels => ParaTool.Core.Schema.BoostMapping.ArmorTypeLabels;
    public static string[] ProficiencyOptions => ParaTool.Core.Schema.BoostMapping.ProficiencyTypes;
    public static string[] ProficiencyLabels => ParaTool.Core.Schema.BoostMapping.ProficiencyLabels;

    /// <summary>DamageTypes without "None" — weapons must have a real damage type.</summary>
    public static string[] DamageTypeOptions => ParaTool.Core.Schema.BoostMapping.DamageTypes[1..];

    /// <summary>Colour-by-damage-type map for DamageType tumbler chip — delegates to shared palette.</summary>
    public static Dictionary<string, Avalonia.Media.Color> DamageTypeColors =>
        ParaTool.App.Themes.DamageTypePalette.Colors;

    public static string[] ThemeOptions =>
    [
        "Swamp", "Aquatic", "Shadowfell", "Arcane", "Celestial",
        "Nature", "Destructive", "War", "Psionic", "Primal"
    ];

    // === Editable properties (in-memory, no auto-save) ===

    public string EditStatId
    {
        get => Artifact.StatId;
        set { if (Artifact.StatId == value) return; Artifact.StatId = value; MarkDirty(); OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); }
    }

    public string EditRarity
    {
        get => Artifact.Rarity;
        set
        {
            if (Artifact.Rarity == value) return;
            Artifact.Rarity = value;
            // Auto-recalculate price based on rarity + pool
            var pool = Artifact.LootPool ?? "Armor";
            var cat = ParaTool.Core.Models.PricingGrid.GetSlotCategory(pool);
            Artifact.ValueOverride = ParaTool.Core.Models.PricingGrid.GetPrice(cat, value);
            MarkDirty();
            OnPropertyChanged();
            OnPropertyChanged(nameof(RarityColor));
            OnPropertyChanged(nameof(RarityGradient));
            OnPropertyChanged(nameof(PreviewRarityText));
            OnPropertyChanged(nameof(EditValueOverride));
        }
    }

    public string EditUsingBase => Artifact.UsingBase;

    /// <summary>Atlas icon key — observable so UI binds refresh when icon is picked.</summary>
    public string EditAtlasIconKey
    {
        get => Artifact.AtlasIconMapKey ?? "";
        set
        {
            if (Artifact.AtlasIconMapKey == value) return;
            Artifact.AtlasIconMapKey = string.IsNullOrWhiteSpace(value) ? null : value;
            Artifact.LookEdited = true;
            MarkDirty();
            OnPropertyChanged();
        }
    }

    public string EditPool
    {
        get => Artifact.LootPool ?? "";
        set
        {
            Artifact.LootPool = string.IsNullOrWhiteSpace(value) ? null : value;
            // Auto-recalculate price
            var cat = ParaTool.Core.Models.PricingGrid.GetSlotCategory(value ?? "Armor");
            Artifact.ValueOverride = ParaTool.Core.Models.PricingGrid.GetPrice(cat, Artifact.Rarity);
            MarkDirty();
            OnPropertyChanged();
            OnPropertyChanged(nameof(EditValueOverride));
        }
    }

    public bool IsThemeSelected(string theme) => Artifact.LootThemes.Contains(theme);

    public void ToggleTheme(string theme)
    {
        if (Artifact.LootThemes.Contains(theme))
            Artifact.LootThemes.Remove(theme);
        else
            Artifact.LootThemes.Add(theme);
        MarkDirty();
    }

    // Type-dependent visibility
    public bool IsArmor => Artifact.StatType == "Armor";
    public bool IsWeapon => Artifact.StatType == "Weapon";

    /// <summary>Show AC only for actual armor/shields, not rings/amulets/etc.</summary>
    public bool ShowArmorClass
    {
        get
        {
            if (!IsArmor) return false;
            var pool = Artifact.LootPool;
            // Rings, Amulets, Cloaks, Boots, Gloves — no AC
            return pool is null or "Armor" or "Clothes" or "Shields" or "Hats";
        }
    }

    // Armor properties
    public string EditArmorClass
    {
        get => Artifact.ArmorClass < 0 ? "" : Artifact.ArmorClass.ToString();
        set { Artifact.ArmorClass = int.TryParse(value, out var v) ? v : -1; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditArmorType
    {
        get => Artifact.ArmorType ?? "";
        set { Artifact.ArmorType = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditProficiencyGroup
    {
        get => Artifact.ProficiencyGroup ?? "";
        set { Artifact.ProficiencyGroup = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    // Weapon properties
    public string EditDamage
    {
        get => Artifact.Damage ?? "";
        set { Artifact.Damage = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditVersatileDamage
    {
        get => Artifact.VersatileDamage ?? "";
        set { Artifact.VersatileDamage = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditDamageType
    {
        get => Artifact.DamageType ?? "";
        set { Artifact.DamageType = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditDefaultBoosts
    {
        get => Artifact.DefaultBoosts ?? "";
        set { Artifact.DefaultBoosts = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditWeaponProperties
    {
        get => Artifact.WeaponProperties ?? "";
        set { Artifact.WeaponProperties = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditBoostsOnEquipMainHand
    {
        get => Artifact.BoostsOnEquipMainHand ?? "";
        set { Artifact.BoostsOnEquipMainHand = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); NotifyPreviewDebounced(nameof(HasMainHandBoosts), nameof(PreviewMainHandText)); }
    }

    public string EditBoostsOnEquipOffHand
    {
        get => Artifact.BoostsOnEquipOffHand ?? "";
        set { Artifact.BoostsOnEquipOffHand = string.IsNullOrWhiteSpace(value) ? null : value; MarkDirty(); OnPropertyChanged(); NotifyPreviewDebounced(nameof(HasOffHandBoosts), nameof(PreviewOffHandText)); }
    }

    public string EditWeight
    {
        get => Artifact.Weight < 0 ? "" : (Artifact.Weight == (int)Artifact.Weight
            ? ((int)Artifact.Weight).ToString()
            : Artifact.Weight.ToString("G", System.Globalization.CultureInfo.InvariantCulture));
        set { Artifact.Weight = double.TryParse(value?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : -1; MarkDirty(); OnPropertyChanged(); }
    }

    public bool EditUnique
    {
        get => Artifact.Unique;
        set { if (Artifact.Unique == value) return; Artifact.Unique = value; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditValueOverride
    {
        get => Artifact.ValueOverride.ToString();
        set { if (int.TryParse(value, out var v)) { Artifact.ValueOverride = v; MarkDirty(); OnPropertyChanged(); } }
    }

    // Mechanics
    public string EditBoosts
    {
        get => Artifact.Boosts;
        set { Artifact.Boosts = value ?? ""; MarkDirty(); OnPropertyChanged(); NotifyPreviewDebounced(nameof(HasBoosts), nameof(PreviewBoostsText)); }
    }

    private string TranslateBoostKey(string key)
    {
        if (key.StartsWith("stat."))
        {
            var statId = key[5..];
            var lang = Localization.Loc.Instance.Lang;
            var name = Controls.SearchPickerChip.ResolveStatDisplayName(statId, lang,
                Controls.BoostBlocksEditor.GlobalResolver, Controls.BoostBlocksEditor.GlobalLocaService);
            return name ?? key;
        }
        return Localization.Loc.Instance[key];
    }

    public string PreviewBoostsText => ParaTool.Core.Schema.BoostMapping.FormatBoostsForPreview(
        Artifact.Boosts, TranslateBoostKey);

    public string PreviewMainHandText => ParaTool.Core.Schema.BoostMapping.FormatBoostsForPreview(
        Artifact.BoostsOnEquipMainHand ?? "", TranslateBoostKey);
    public bool HasMainHandBoosts => !string.IsNullOrEmpty(Artifact.BoostsOnEquipMainHand);

    public string PreviewOffHandText => ParaTool.Core.Schema.BoostMapping.FormatBoostsForPreview(
        Artifact.BoostsOnEquipOffHand ?? "", TranslateBoostKey);
    public bool HasOffHandBoosts => !string.IsNullOrEmpty(Artifact.BoostsOnEquipOffHand);

    public string EditPassivesOnEquip
    {
        get => Artifact.PassivesOnEquip;
        set { Artifact.PassivesOnEquip = value ?? ""; MarkDirty(); OnPropertyChanged(); }
    }

    public string EditStatusOnEquip
    {
        get => Artifact.StatusOnEquip;
        set
        {
            var oldSet = SplitSemicolon(Artifact.StatusOnEquip);
            var newSet = SplitSemicolon(value ?? "");
            foreach (var removed in oldSet.Except(newSet, StringComparer.OrdinalIgnoreCase))
                if (!Artifact.RemovedStatuses.Contains(removed, StringComparer.OrdinalIgnoreCase))
                    Artifact.RemovedStatuses.Add(removed);
            foreach (var added in newSet.Except(oldSet, StringComparer.OrdinalIgnoreCase))
                Artifact.RemovedStatuses.RemoveAll(n => n.Equals(added, StringComparison.OrdinalIgnoreCase));

            Artifact.StatusOnEquip = value ?? "";
            MarkDirty();
            OnPropertyChanged();
            foreach (var card in StatusVMs) card.NotifyApplyChanged();
        }
    }

    public string EditSpellsOnEquip
    {
        get => Artifact.SpellsOnEquip;
        set
        {
            var oldSet = SplitSemicolon(Artifact.SpellsOnEquip);
            var newSet = SplitSemicolon(value ?? "");
            foreach (var removed in oldSet.Except(newSet, StringComparer.OrdinalIgnoreCase))
                if (!Artifact.RemovedSpells.Contains(removed, StringComparer.OrdinalIgnoreCase))
                    Artifact.RemovedSpells.Add(removed);
            foreach (var added in newSet.Except(oldSet, StringComparer.OrdinalIgnoreCase))
                Artifact.RemovedSpells.RemoveAll(n => n.Equals(added, StringComparison.OrdinalIgnoreCase));

            Artifact.SpellsOnEquip = value ?? "";
            MarkDirty();
            OnPropertyChanged();
            // Cards show "Granted on equip" from this list, whichever section changed it.
            foreach (var card in SpellVMs) card.NotifyGrantChanged();
            OnPropertyChanged(nameof(HasGrantedSpells));
        }
    }

    private static HashSet<string> SplitSemicolon(string? s) =>
        new(
            (s ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    // Localization
    public string EditDisplayName
    {
        get => GetLangValue(Artifact.DisplayName);
        set
        {
            if (GetLangValue(Artifact.DisplayName) == (value ?? "")) return;
            SetLangValue(Artifact.DisplayName, value);
            Artifact.LookEdited = true;
            MarkDirty(); OnPropertyChanged(); NotifyPreviewDebounced(nameof(DisplayLabel), nameof(PreviewName));
        }
    }

    public string EditDescription
    {
        get => GetLangValue(Artifact.Description);
        set
        {
            if (GetLangValue(Artifact.Description) == (value ?? "")) return;
            SetLangValue(Artifact.Description, value);
            Artifact.LookEdited = true;
            MarkDirty(); OnPropertyChanged(); NotifyPreviewDebounced(nameof(PreviewDescription), nameof(HasDescription));
        }
    }

    // === Passives (editable list) ===

    public ObservableCollection<PassiveVM> PassiveVMs { get; } = [];

    public void AddExistingPassive(string passiveName, Core.Parsing.StatsResolver? resolver,
        Core.Services.LocaService? locaService = null)
    {
        // Check if already added
        if (PassiveVMs.Any(p => p.Name.Equals(passiveName, StringComparison.OrdinalIgnoreCase)))
            return;

        // Fresh loca handles from the start. The copy is compiled under its own per-artifact
        // entry name, but reusing the source passive's handles would still point its text at
        // the original — renaming or rewriting the copy rewrote the passive on the item it was
        // taken from. The source's text is read below and kept, only the handles are new.
        var (copyNameHandle, copyDescHandle) = Core.Localization.HandleGenerator.NewPair();
        var passive = new Core.Artifacts.PassiveDefinition
        {
            Name = passiveName,
            UsingBase = passiveName,
            Properties = "Highlighted",
            DisplayNameHandle = copyNameHandle,
            DescriptionHandle = copyDescHandle,
        };

        var lang = Localization.Loc.Instance.Lang;

        // Resolve fields from stats
        if (resolver != null)
        {
            var fields = resolver.ResolveAll(passiveName);
            if (fields.TryGetValue("Properties", out var props)) passive.Properties = props;
            if (fields.TryGetValue("Boosts", out var boosts)) passive.Boosts = boosts;
            if (fields.TryGetValue("BoostContext", out var ctx)) passive.BoostContext = ctx;
            if (fields.TryGetValue("BoostConditions", out var cond)) passive.BoostConditions = cond;
            if (fields.TryGetValue("StatsFunctors", out var sf)) passive.StatsFunctors = sf;
            if (fields.TryGetValue("StatsFunctorContext", out var sfc)) passive.StatsFunctorContext = sfc;
            if (fields.TryGetValue("Conditions", out var conditions)) passive.Conditions = conditions;
            if (fields.TryGetValue("DescriptionParams", out var dp)) passive.DescriptionParams = dp;
            if (fields.TryGetValue("Icon", out var icon)) passive.Icon = icon;

            // Resolve DisplayName from loca handle
            if (fields.TryGetValue("DisplayName", out var dnHandleRaw))
            {
                var dnHandle = Core.Localization.HandleGenerator.Parse(dnHandleRaw).handle;
                // Until the text is edited the copy shows the source's, in every language.
                passive.SourceDisplayNameHandle = dnHandle;
                if (locaService != null)
                {
                    var resolved = locaService.ResolveHandle(dnHandle, lang);
                    if (resolved != null) passive.DisplayName[lang] = BbCode.FromBg3Xml(resolved);
                    if (lang != "en") { var en = locaService.ResolveHandle(dnHandle, "en"); if (en != null) passive.DisplayName["en"] = BbCode.FromBg3Xml(en); }
                }
                // Fallback: vanilla loca
                if (string.IsNullOrEmpty(passive.DisplayName.GetValueOrDefault(lang)))
                {
                    var vn = Core.Services.VanillaLocaService.GetDisplayName(passiveName, lang);
                    if (vn != null) passive.DisplayName[lang] = BbCode.FromBg3Xml(vn);
                }
            }

            // Resolve Description from loca handle
            if (fields.TryGetValue("Description", out var descHandleRaw))
            {
                var descHandle = Core.Localization.HandleGenerator.Parse(descHandleRaw).handle;
                passive.SourceDescriptionHandle = descHandle;
                if (locaService != null)
                {
                    var resolved = locaService.ResolveHandle(descHandle, lang);
                    if (resolved != null) passive.Description[lang] = BbCode.FromBg3Xml(resolved);
                    if (lang != "en") { var en = locaService.ResolveHandle(descHandle, "en"); if (en != null) passive.Description["en"] = BbCode.FromBg3Xml(en); }
                }
                // Fallback: vanilla loca
                if (string.IsNullOrEmpty(passive.Description.GetValueOrDefault(lang)))
                {
                    var vd = Core.Services.VanillaLocaService.GetDescription(passiveName, lang);
                    if (vd != null) passive.Description[lang] = BbCode.FromBg3Xml(vd);
                }
            }
        }

        Artifact.Passives.Add(passive);
        PassiveVMs.Add(new PassiveVM(passive, this));

        // Re-adding a previously deleted passive clears its tombstone so the
        // compiler stops filtering it out.
        if (!string.IsNullOrEmpty(passive.Name))
            Artifact.RemovedPassives.RemoveAll(n => n.Equals(passive.Name, StringComparison.OrdinalIgnoreCase));

        RecordEdit();
        OnPropertyChanged(nameof(HasPassives));
    }

    public void RemovePassive(PassiveVM pvm)
    {
        var name = pvm.Passive.Name;
        Artifact.Passives.Remove(pvm.Passive);
        PassiveVMs.Remove(pvm);

        // Tombstone: remember the user deleted this, so compiler doesn't resurrect
        // it from PassivesOnEquip inherited from the base item.
        if (!string.IsNullOrEmpty(name) && !Artifact.RemovedPassives.Contains(name, StringComparer.OrdinalIgnoreCase))
            Artifact.RemovedPassives.Add(name);

        RecordEdit();
        OnPropertyChanged(nameof(HasPassives));
    }

    public void AddNewPassive()
    {
        // Generate loca handles upfront so even a newly-added-and-forgotten passive
        // still gets a stats DisplayName/Description field in the compiled output —
        // BG3 wouldn't show the passive at all without at least a DisplayName handle.
        var (nameHandle, descHandle) = Core.Localization.HandleGenerator.NewPair();
        var name = "Passive_New_" + Guid.NewGuid().ToString("N")[..6];
        var passive = new Core.Artifacts.PassiveDefinition
        {
            Name = name,
            Properties = "Highlighted",
            DisplayNameHandle = nameHandle,
            DescriptionHandle = descHandle,
        };
        // Seed a placeholder display name so the user sees SOMETHING in game rather
        // than a blank passive row if they forget to fill it in.
        passive.DisplayName["en"] = "New Passive";
        passive.DisplayName["ru"] = "Новая пассивка";
        Artifact.Passives.Add(passive);
        PassiveVMs.Add(new PassiveVM(passive, this));

        Artifact.RemovedPassives.RemoveAll(n => n.Equals(passive.Name, StringComparison.OrdinalIgnoreCase));

        RecordEdit();
        OnPropertyChanged(nameof(HasPassives));
    }

    public void LoadPassivesFromArtifact()
    {
        PassiveVMs.Clear();
        foreach (var p in Artifact.Passives ?? [])
        {
            if (p != null)
                PassiveVMs.Add(new PassiveVM(p, this));
        }
        OnPropertyChanged(nameof(HasPassives));
        // Spell and status cards load at every point passives do.
        LoadSpellsFromArtifact();
        LoadStatusesFromArtifact();
    }

    // === Spells (cards cloned from existing spells) ===

    public ObservableCollection<SpellVM> SpellVMs { get; } = [];

    public void AddExistingSpell(string spellName, Core.Parsing.StatsResolver? resolver,
        Core.Services.LocaService? locaService = null)
    {
        if (SpellVMs.Any(s => s.Spell.Name.Equals(spellName, StringComparison.OrdinalIgnoreCase)
                              || (s.Spell.UsingBase?.Equals(spellName, StringComparison.OrdinalIgnoreCase) ?? false)))
            return;

        // Starts as a new spell of this item: the compiler renames it and `using`s the original,
        // with fresh loca handles so editing the text never rewrites the original's.
        // A container comes with its variants: that is where its effects live.
        var spell = SpellCloner.CloneWithVariants(spellName, resolver);

        var lang = Loc.Instance.Lang;
        foreach (var card in spell.WithVariants())
        {
            var source = card.UsingBase ?? card.Name;
            foreach (var l in new[] { "en", "ru", lang }.Distinct())
            {
                card.DisplayName[l] = ResolveSpellText(card.SourceDisplayNameHandle, source, l, locaService, isDescription: false, resolver);
                card.Description[l] = ResolveSpellText(card.SourceDescriptionHandle, source, l, locaService, isDescription: true, resolver);
            }
        }

        Artifact.Spells.Add(spell);
        SpellVMs.Add(new SpellVM(spell, this));

        // The workshop only creates the spell. The player grants it (on equip, through a passive, an
        // UnlockSpell boost) — or leaves it alone as a rebalance of the original.
        RecordEdit();
    }

    private static string ResolveSpellText(string? handle, string spellName, string lang,
        Core.Services.LocaService? locaService, bool isDescription, Core.Parsing.StatsResolver? resolver = null)
    {
        if (!string.IsNullOrEmpty(handle) && locaService?.ResolveHandle(handle, lang) is { } text)
            return BbCode.FromBg3Xml(text);
        // Vanilla text is keyed by spell name. A mod spell that inherits its text through `using`
        // (AMP_Kyzr_Shatter_3 using Target_Shatter_3) has no row of its own, so walk up to one that does.
        string? name = spellName;
        for (int depth = 0; name != null && depth < 20; depth++, name = resolver?.Get(name)?.Using)
        {
            var found = isDescription
                ? Core.Services.VanillaLocaService.GetDescription(name, lang)
                : Core.Services.VanillaLocaService.GetDisplayName(name, lang);
            // The embedded vanilla loca keeps the game's escaped markup (&lt;LSTag …&gt;), same as a handle's text.
            if (!string.IsNullOrEmpty(found)) return BbCode.FromBg3Xml(found);
        }
        return "";
    }

    private static readonly System.Text.RegularExpressions.Regex UnlockSpellRegex =
        new(@"\bUnlockSpell\(\s*([A-Za-z0-9_]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Passives on this item whose Boosts unlock the spell card.</summary>
    internal List<PassiveDefinition> GrantPassivesFor(SpellDefinition spell) =>
        (Artifact.Passives ?? [])
            .Where(p => !string.IsNullOrEmpty(p.Boosts) && UnlockSpellRegex.Matches(p.Boosts).Any(m =>
                m.Groups[1].Value.Equals(spell.Name, StringComparison.OrdinalIgnoreCase)
                || m.Groups[1].Value.Equals(spell.UsingBase, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>
    /// Switches a spell card between "unlocked on equip" and "unlocked by a passive". The passive
    /// is hidden and comes up expanded so its condition can be set right away.
    /// </summary>
    public void SetSpellGrantedThroughPassive(SpellVM svm, bool viaPassive)
    {
        var spell = svm.Spell;
        var names = new[] { spell.Name, spell.UsingBase ?? "" };
        if (viaPassive)
        {
            if (GrantPassivesFor(spell).Count > 0) return;
            EditSpellsOnEquip = string.Join(";", (Artifact.SpellsOnEquip ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));

            var (nameHandle, descHandle) = Core.Localization.HandleGenerator.NewPair();
            int n = 1;
            string passiveName;
            do passiveName = $"{Artifact.StatId}_Grant_{n++}";
            while (Artifact.Passives.Any(p => p.Name.Equals(passiveName, StringComparison.OrdinalIgnoreCase)));
            var passive = new PassiveDefinition
            {
                Name = passiveName,
                Properties = "IsHidden",
                Boosts = $"UnlockSpell({spell.Name})",
                DisplayNameHandle = nameHandle,
                DescriptionHandle = descHandle,
            };
            foreach (var (lang, text) in spell.DisplayName)
                passive.DisplayName[lang] = text;
            Artifact.Passives.Add(passive);
            Artifact.RemovedPassives.RemoveAll(p => p.Equals(passiveName, StringComparison.OrdinalIgnoreCase));
            PassiveVMs.Add(new PassiveVM(passive, this) { IsExpanded = true });
            OnPropertyChanged(nameof(HasPassives));
        }
        else
        {
            RemoveGrantPassives(spell);
        }
        RecordEdit();
        svm.NotifyGrantChanged();
        OnPropertyChanged(nameof(HasGrantedSpells));
    }

    /// <summary>Listed in this item's granted spells (by the card's name or the spell it was cloned from).</summary>
    internal bool IsSpellGrantedOnEquip(SpellDefinition spell) =>
        SplitSemicolon(Artifact.SpellsOnEquip).Any(n =>
            n.Equals(spell.Name, StringComparison.OrdinalIgnoreCase)
            || n.Equals(spell.UsingBase ?? "", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Grants a spell card on equip or takes it off the granted spells. Granting on equip replaces
    /// a grant through a passive, the same way the passive grant replaces this one.
    /// </summary>
    public void SetSpellGrantedOnEquip(SpellVM svm, bool onEquip)
    {
        var spell = svm.Spell;
        var names = new[] { spell.Name, spell.UsingBase ?? "" };
        if (onEquip)
        {
            if (IsSpellGrantedOnEquip(spell)) return;
            RemoveGrantPassives(spell);
            EditSpellsOnEquip = string.IsNullOrEmpty(Artifact.SpellsOnEquip) ? spell.Name : Artifact.SpellsOnEquip + ";" + spell.Name;
        }
        else
        {
            EditSpellsOnEquip = string.Join(";", (Artifact.SpellsOnEquip ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));
        }
        RecordEdit();
        svm.NotifyGrantChanged();
    }

    private void RemoveGrantPassives(SpellDefinition spell)
    {
        foreach (var p in GrantPassivesFor(spell))
        {
            if (PassiveVMs.FirstOrDefault(v => v.Passive == p) is { } pvm) RemovePassive(pvm);
            else Artifact.Passives.Remove(p);
        }
    }

    public void RemoveSpell(SpellVM svm)
    {
        Artifact.Spells.Remove(svm.Spell);
        SpellVMs.Remove(svm);
        foreach (var p in GrantPassivesFor(svm.Spell))
        {
            if (PassiveVMs.FirstOrDefault(v => v.Passive == p) is { } pvm) RemovePassive(pvm);
            else Artifact.Passives.Remove(p);
        }
        DropUnusedSummons();

        // Stop granting it; the SpellsOnEquip setter leaves a tombstone so the base item's
        // own list doesn't bring it back.
        var names = new[] { svm.Spell.Name, svm.Spell.UsingBase ?? "" };
        var kept = (Artifact.SpellsOnEquip ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase));
        EditSpellsOnEquip = string.Join(";", kept);

        RecordEdit();
    }

    /// <summary>Starts a creature card: a copy of the creature the row's Summon() spawns.</summary>
    public void EditCreature(SummonVM row, Core.Parsing.StatsResolver? resolver)
    {
        if (row.IsEdited) return;
        var summon = SummonCloner.CloneFrom(row.TemplateUuid, resolver);
        if (summon == null) return;
        Artifact.Summons.Add(summon);
        RecordEdit();
        row.Refresh();
    }

    /// <summary>Drops the creature card; the spell summons the original creature again.</summary>
    public void ResetCreature(SummonVM row)
    {
        Artifact.Summons.RemoveAll(s => s.ParentTemplateUuid.Equals(row.TemplateUuid, StringComparison.OrdinalIgnoreCase));
        RecordEdit();
        row.Refresh();
    }

    /// <summary>Creature cards no spell card summons any more.</summary>
    internal void DropUnusedSummons()
    {
        var used = new HashSet<string>(
            SpellVMs.SelectMany(s => s.WithVariants()).SelectMany(s => s.SummonedTemplates()), StringComparer.OrdinalIgnoreCase);
        Artifact.Summons.RemoveAll(s => !used.Contains(s.ParentTemplateUuid));
    }

    public void LoadSpellsFromArtifact()
    {
        SpellVMs.Clear();
        foreach (var s in Artifact.Spells ?? [])
            if (s != null)
                SpellVMs.Add(new SpellVM(s, this));
        OnPropertyChanged(nameof(HasGrantedSpells));
    }

    // === Statuses (cards copied from existing statuses or made from scratch) ===

    public ObservableCollection<StatusVM> StatusVMs { get; } = [];

    public void AddExistingStatus(string statusName, Core.Parsing.StatsResolver? resolver,
        Core.Services.LocaService? locaService = null)
    {
        if (StatusVMs.Any(s => s.Status.Name.Equals(statusName, StringComparison.OrdinalIgnoreCase)
                               || (s.Status.UsingBase?.Equals(statusName, StringComparison.OrdinalIgnoreCase) ?? false)))
            return;

        // Starts as a status of this item: the compiler renames it, `using`s the original and points
        // this item's ApplyStatus/StatusOnEquip at the copy. Text it keeps stays the original's.
        var status = StatusCloner.CloneFrom(statusName, resolver);
        foreach (var l in new[] { "en", "ru", Loc.Instance.Lang }.Distinct())
        {
            status.DisplayName[l] = ResolveSpellText(status.SourceDisplayNameHandle, statusName, l, locaService, isDescription: false, resolver);
            status.Description[l] = ResolveSpellText(status.SourceDescriptionHandle, statusName, l, locaService, isDescription: true, resolver);
        }
        Artifact.Statuses.Add(status);
        StatusVMs.Add(new StatusVM(status, this));
        RecordEdit();
    }

    /// <summary>A status of this item made from scratch, opened for editing.</summary>
    public void AddNewStatus()
    {
        var status = StatusCloner.CreateBlank(Artifact);
        status.DisplayName["en"] = "New status";
        status.DisplayName["ru"] = "Новый статус";
        status.DisplayNameEdited = true;
        Artifact.Statuses.Add(status);
        StatusVMs.Add(new StatusVM(status, this) { IsExpanded = true });
        RecordEdit();
    }

    public void RemoveStatusCard(StatusVM svm)
    {
        Artifact.Statuses.Remove(svm.Status);
        StatusVMs.Remove(svm);
        // Stop applying it on equip; the StatusOnEquip setter leaves a tombstone so the base item's
        // own list doesn't bring it back (same as removing a spell card).
        var names = new[] { svm.Status.Name };
        if (SplitSemicolon(Artifact.StatusOnEquip).Contains(svm.Status.Name))
            EditStatusOnEquip = string.Join(";", (Artifact.StatusOnEquip ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));
        RecordEdit();
    }

    /// <summary>Listed in this item's StatusOnEquip (by the card's name or the status it was copied from).</summary>
    internal bool IsStatusAppliedOnEquip(StatusDefinition status) =>
        SplitSemicolon(Artifact.StatusOnEquip).Any(n =>
            n.Equals(status.Name, StringComparison.OrdinalIgnoreCase)
            || n.Equals(status.UsingBase ?? "", StringComparison.OrdinalIgnoreCase) && !status.EditOriginal && status.UsingBase != null);

    public void SetStatusAppliedOnEquip(StatusVM svm, bool onEquip)
    {
        var status = svm.Status;
        if (onEquip)
        {
            if (IsStatusAppliedOnEquip(status)) return;
            EditStatusOnEquip = string.IsNullOrEmpty(Artifact.StatusOnEquip) ? status.Name : Artifact.StatusOnEquip + ";" + status.Name;
        }
        else
        {
            var names = new[] { status.Name, status.UsingBase ?? "" };
            EditStatusOnEquip = string.Join(";", (Artifact.StatusOnEquip ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));
        }
        RecordEdit();
        svm.NotifyApplyChanged();
    }

    public void LoadStatusesFromArtifact()
    {
        StatusVMs.Clear();
        foreach (var s in Artifact.Statuses ?? [])
            if (s != null)
                StatusVMs.Add(new StatusVM(s, this));
    }

    /// <summary>Card pictures follow the icon library, which finishes building after the cards exist.</summary>
    public void RefreshCardIcons()
    {
        foreach (var s in StatusVMs) s.RefreshIcon();
        foreach (var s in SpellVMs.SelectMany(c => c.WithVariants())) s.RefreshIcon();
    }

    // === Preview ===

    public string PreviewName => !string.IsNullOrEmpty(GetPreviewName()) ? GetPreviewName() : Artifact.StatId;
    public string PreviewRarityText => Loc.Instance.RarityName(Artifact.Rarity);
    public string PreviewSlot => Artifact.LootPool != null ? Loc.Instance.PoolName(Artifact.LootPool) : Artifact.StatType;
    public string PreviewSubtitle => $"{PreviewRarityText} · {PreviewSlot}";
    public string PreviewUsing => !string.IsNullOrEmpty(Artifact.UsingBase) ? $"using {Artifact.UsingBase}" : "";
    public string PreviewDescription => GetLangValue(Artifact.Description);
    public bool HasBoosts => !string.IsNullOrWhiteSpace(Artifact.Boosts);
    public bool HasPassives => (Artifact.Passives?.Count ?? 0) > 0;
    /// <summary>Any spell card the item grants — the preview lists those, not the workshop's drafts.</summary>
    public bool HasGrantedSpells => SpellVMs.Any(s => s.IsGranted);
    public bool HasDescription => !string.IsNullOrWhiteSpace(PreviewDescription);

    public List<(string name, string description)> GetPassiveTexts()
    {
        var lang = EditLang;
        return (Artifact.Passives ?? [])
            .Where(p => !p.Properties.Contains("IsHidden", StringComparison.OrdinalIgnoreCase))
            .Select(p =>
            {
                var name = p.DisplayName.TryGetValue(lang, out var n) && !string.IsNullOrEmpty(n) ? n : p.Name;
                var desc = p.Description.TryGetValue(lang, out var d) ? d : "";
                return (name, desc);
            })
            .Where(t => !string.IsNullOrEmpty(t.name))
            .ToList();
    }

    // === Helpers ===

    private void MarkDirty([System.Runtime.CompilerServices.CallerMemberName] string? action = null)
        => RecordEdit(action);

    // === Unified action journal + undo/redo (Ctrl+Z / Ctrl+Shift+Z) ===
    // Linear history of full ArtifactDefinition snapshots with a cursor. Every editable
    // action is logged here (fields, boosts, passives, conditions...) so the Journal tab
    // shows one unified timeline and Ctrl+Z just walks the cursor back. Rapid edits to the
    // same burst are coalesced (500ms debounce) into one entry.

    /// <summary>One step in the action journal (shown in the Journal tab).</summary>
    public sealed class JournalEntry
    {
        public string Label { get; init; } = "";
        public string Time { get; init; } = "";
        public bool IsFuture { get; init; }   // undone (redo-able) — shown dimmed
        public bool IsCurrent { get; init; }  // the state currently shown — highlighted
        public int HistoryIndex { get; init; } // index into _hist this action produced
        public string Marker => IsCurrent ? "▶" : "";
    }

    private sealed class HistNode
    {
        public string Json = "";
        public string Label = "";
        public string Time = "";
    }

    /// <summary>Newest-first list of logged actions for the Journal tab.</summary>
    public ObservableCollection<JournalEntry> Journal { get; } = [];
    public bool HasJournal => Journal.Count > 0;

    private readonly List<HistNode> _hist = [];
    private int _cursor = -1;
    private bool _suppressUndo;
    private DispatcherTimer? _undoDebounce;
    private string? _pendingLabel;
    private const int MaxHistory = 30;

    /// <summary>Raised after an undo/redo/jump restore so the view can rebuild code-behind chips.</summary>
    public event Action? Restored;

    /// <summary>Mark dirty and schedule a journal snapshot for the current edit burst.
    /// <paramref name="action"/> defaults to the calling member name (the Edit* setter or
    /// the passive add/remove method) which maps to a localized journal label.</summary>
    internal void RecordEdit([System.Runtime.CompilerServices.CallerMemberName] string? action = null)
    {
        IsDirty = true;
        if (_suppressUndo) return;

        if (_hist.Count == 0) ResetUndoBaseline();
        // First edit of a burst sets the burst's label.
        if (_undoDebounce is not { IsEnabled: true })
            _pendingLabel = LabelFor(action);

        _undoDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _undoDebounce.Stop();
        _undoDebounce.Tick -= OnUndoBurstSettled;
        _undoDebounce.Tick += OnUndoBurstSettled;
        _undoDebounce.Start();
    }

    private void OnUndoBurstSettled(object? sender, EventArgs e) => CommitUndoBurst();

    /// <summary>Commit the in-flight burst as a new journal entry at the cursor.</summary>
    private void CommitUndoBurst()
    {
        _undoDebounce?.Stop();
        if (_hist.Count == 0) { ResetUndoBaseline(); return; }
        var current = ArtifactUndoStack.Snapshot(Artifact);
        if (current == _hist[_cursor].Json) return; // nothing actually changed

        // Truncate any redo branch (we're committing a new action past the cursor).
        if (_cursor < _hist.Count - 1)
            _hist.RemoveRange(_cursor + 1, _hist.Count - _cursor - 1);

        _hist.Add(new HistNode { Json = current, Label = _pendingLabel ?? GenericLabel(), Time = NowStr() });
        _cursor = _hist.Count - 1;
        _pendingLabel = null;

        // Cap depth (drop oldest, keep baseline semantics by shifting).
        while (_hist.Count > MaxHistory) { _hist.RemoveAt(0); _cursor--; }

        RebuildJournal();
    }

    /// <summary>Seed the baseline so the Journal shows the "Opened" state even before edits.</summary>
    internal void EnsureHistory() { if (_hist.Count == 0) ResetUndoBaseline(); }

    /// <summary>Initialise the history baseline at the current state (item open / programmatic load).</summary>
    internal void ResetUndoBaseline()
    {
        _undoDebounce?.Stop();
        _hist.Clear();
        _hist.Add(new HistNode { Json = ArtifactUndoStack.Snapshot(Artifact), Label = "", Time = NowStr() });
        _cursor = 0;
        _pendingLabel = null;
        RebuildJournal();
    }

    /// <summary>Ctrl+Z — step the cursor back one action.</summary>
    internal bool ApplyUndo()
    {
        CommitUndoBurst();
        if (_cursor <= 0) return false;
        _cursor--;
        RestoreCurrent();
        return true;
    }

    /// <summary>Ctrl+Shift+Z — step the cursor forward one action.</summary>
    internal bool ApplyRedo()
    {
        CommitUndoBurst();
        if (_cursor >= _hist.Count - 1) return false;
        _cursor++;
        RestoreCurrent();
        return true;
    }

    /// <summary>Jump to a specific history state (clicked in the Journal tab).</summary>
    internal void JumpToHistory(int historyIndex)
    {
        CommitUndoBurst();
        if (historyIndex < 0 || historyIndex >= _hist.Count || historyIndex == _cursor) return;
        _cursor = historyIndex;
        RestoreCurrent();
    }

    /// <summary>Revert to a saved version snapshot, recorded as a journal action.</summary>
    internal void RevertTo(ArtifactDefinition version)
    {
        CommitUndoBurst();
        if (_hist.Count == 0) ResetUndoBaseline();
        _suppressUndo = true;
        try
        {
            Artifact.CopyFrom(version); // throwaway deserialized snapshot
            IsDirty = true;
            RefreshAll();
        }
        finally { _suppressUndo = false; }
        // Log the revert as a new action.
        if (_cursor < _hist.Count - 1)
            _hist.RemoveRange(_cursor + 1, _hist.Count - _cursor - 1);
        _hist.Add(new HistNode { Json = ArtifactUndoStack.Snapshot(Artifact), Label = LabelFor("Revert"), Time = NowStr() });
        _cursor = _hist.Count - 1;
        while (_hist.Count > MaxHistory) { _hist.RemoveAt(0); _cursor--; }
        RebuildJournal();
    }

    private void RestoreCurrent()
    {
        var snap = ArtifactUndoStack.Deserialize(_hist[_cursor].Json);
        if (snap == null) return;
        _suppressUndo = true;
        try
        {
            Artifact.CopyFrom(snap);
            IsDirty = true;
            RefreshAll();
        }
        finally { _suppressUndo = false; }
        RebuildJournal();
        Restored?.Invoke();
    }

    private void RebuildJournal()
    {
        Journal.Clear();
        // Photoshop-style: newest action at top … oldest action … "Opened" baseline at bottom.
        // The current state (cursor) is highlighted; undone (future) states are dimmed.
        for (int i = _hist.Count - 1; i >= 0; i--)
            Journal.Add(new JournalEntry
            {
                Label = i == 0 ? Loc.Instance["JrnOpened"] : _hist[i].Label,
                Time = _hist[i].Time,
                IsFuture = i > _cursor,
                IsCurrent = i == _cursor,
                HistoryIndex = i,
            });
        OnPropertyChanged(nameof(HasJournal));
    }

    /// <summary>True once any action has been logged (more than just the baseline).</summary>
    public bool HasActions => _hist.Count > 1;

    private static string NowStr() => DateTime.Now.ToString("T", Loc.Instance.Culture);
    private static string GenericLabel() => Loc.Instance["JrnEdit"];

    /// <summary>Resolve an action key to a localized journal label (reusing existing Loc keys).</summary>
    private static string LabelFor(string? action)
    {
        if (!string.IsNullOrEmpty(action) && ActionLabelKeys.TryGetValue(action, out var locKey))
            return Loc.Instance[locKey];
        return GenericLabel();
    }

    /// <summary>Maps an edit action (property/method name) to a Loc key for the journal label.</summary>
    private static readonly Dictionary<string, string> ActionLabelKeys = new()
    {
        ["EditStatId"] = "JrnStatId",
        ["EditRarity"] = "FieldRarity",
        ["EditPool"] = "ChipSlot",
        ["ToggleTheme"] = "ChipThemes",
        ["EditUnique"] = "LblUnique",
        ["EditWeight"] = "LblWeight",
        ["EditValueOverride"] = "FieldValue",
        ["EditArmorClass"] = "LblArmorClass",
        ["EditArmorType"] = "LblArmorType",
        ["EditProficiencyGroup"] = "LblProficiency",
        ["EditDamage"] = "LblDamage",
        ["EditDamageType"] = "LblDamageType",
        ["EditVersatileDamage"] = "LblVersatile",
        ["EditWeaponProperties"] = "JrnWeaponProps",
        ["EditDefaultBoosts"] = "LblDefaultBoosts",
        ["EditBoosts"] = "LblBoosts",
        ["EditBoostsOnEquipMainHand"] = "JrnMainHand",
        ["EditBoostsOnEquipOffHand"] = "JrnOffHand",
        ["EditPassivesOnEquip"] = "LblPassives",
        ["EditStatusOnEquip"] = "LblStatuses",
        ["EditSpellsOnEquip"] = "LblSpells",
        ["EditDisplayName"] = "FieldName",
        ["EditDescription"] = "FieldDescription",
        ["EditAtlasIconKey"] = "LblIcon",
        ["AddExistingPassive"] = "JrnAddPassive",
        ["AddNewPassive"] = "JrnAddPassive",
        ["RemovePassive"] = "JrnRemovePassive",
        ["AddExistingSpell"] = "JrnAddSpell",
        ["RemoveSpell"] = "JrnRemoveSpell",
        ["SetSpellGrantedThroughPassive"] = "LblGrantViaPassive",
        ["SetSpellGrantedOnEquip"] = "LblGrantOnEquip",
        ["AddExistingStatus"] = "JrnAddStatus",
        ["AddNewStatus"] = "JrnAddStatus",
        ["RemoveStatusCard"] = "JrnRemoveStatus",
        ["SetStatusAppliedOnEquip"] = "LblApplyOnEquip",
        ["SetIcon"] = "LblSpellIcon",
        ["EditCreature"] = "BtnEditCreature",
        ["ResetCreature"] = "BtnResetCreature",
        ["EditProperties"] = "LblProperties",
        ["EditBoostContext"] = "LblBoosts",
        ["EditBoostConditions"] = "LblCondition",
        ["EditConditions"] = "LblCondition",
        ["EditStatsFunctors"] = "LblAction",
        ["EditStatsFunctorContext"] = "LblAction",
        ["EditDescriptionParams"] = "FieldDescription",
        ["EditIcon"] = "LblIcon",
        ["Revert"] = "JrnRevert",
    };

    // Debounce preview updates to avoid UI lag on every keystroke
    private DispatcherTimer? _previewDebounce;
    private readonly HashSet<string> _pendingNotifications = new();

    private void NotifyPreviewDebounced(params string[] propertyNames)
    {
        foreach (var name in propertyNames)
            _pendingNotifications.Add(name);

        _previewDebounce?.Stop();
        _previewDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _previewDebounce.Tick -= FlushPreviewNotifications;
        _previewDebounce.Tick += FlushPreviewNotifications;
        _previewDebounce.Start();
    }

    private void FlushPreviewNotifications(object? sender, EventArgs e)
    {
        _previewDebounce?.Stop();
        foreach (var name in _pendingNotifications)
            OnPropertyChanged(name);
        _pendingNotifications.Clear();
    }

    private string GetLocalizedName()
    {
        var lang = Loc.Instance.Lang;
        if (Artifact.DisplayName.TryGetValue(lang, out var n) && !string.IsNullOrEmpty(n)) return n;
        if (Artifact.DisplayName.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
        return "";
    }

    /// <summary>Name for preview — uses editing language (preview selector), not UI language.</summary>
    private string GetPreviewName()
    {
        var lang = EditLang;
        if (Artifact.DisplayName.TryGetValue(lang, out var n) && !string.IsNullOrEmpty(n)) return n;
        if (Artifact.DisplayName.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
        return "";
    }

    private string GetLangValue(Dictionary<string, string> dict)
    {
        var lang = EditLang;
        if (dict.TryGetValue(lang, out var v) && !string.IsNullOrEmpty(v)) return v;
        if (dict.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
        return "";
    }

    private void SetLangValue(Dictionary<string, string> dict, string? value)
    {
        dict[EditLang] = value ?? "";
    }

    public void RefreshAll()
    {
        OnPropertyChanged(nameof(DisplayLabel));
        OnPropertyChanged(nameof(RarityColor)); OnPropertyChanged(nameof(RarityGradient)); OnPropertyChanged(nameof(RarityGlowBottom));
        OnPropertyChanged(nameof(PreviewName));
        OnPropertyChanged(nameof(PreviewRarityText));
        OnPropertyChanged(nameof(PreviewSlot));
        OnPropertyChanged(nameof(PreviewSubtitle));
        OnPropertyChanged(nameof(PreviewDescription));
        OnPropertyChanged(nameof(HasDescription));
        OnPropertyChanged(nameof(HasBoosts));
        OnPropertyChanged(nameof(PreviewBoostsText));
        OnPropertyChanged(nameof(HasMainHandBoosts));
        OnPropertyChanged(nameof(PreviewMainHandText));
        OnPropertyChanged(nameof(HasOffHandBoosts));
        OnPropertyChanged(nameof(PreviewOffHandText));
        OnPropertyChanged(nameof(HasPassives));
        OnPropertyChanged(nameof(EditDisplayName));
        OnPropertyChanged(nameof(EditDescription));
        OnPropertyChanged(nameof(EditBoosts));
        OnPropertyChanged(nameof(EditPassivesOnEquip));
        OnPropertyChanged(nameof(EditStatusOnEquip));
        OnPropertyChanged(nameof(EditSpellsOnEquip));
        // Remaining editable fields — so item-level Undo/Redo refreshes every control.
        OnPropertyChanged(nameof(EditStatId));
        OnPropertyChanged(nameof(EditRarity));
        OnPropertyChanged(nameof(EditPool));
        OnPropertyChanged(nameof(EditUnique));
        OnPropertyChanged(nameof(EditWeight));
        OnPropertyChanged(nameof(EditValueOverride));
        OnPropertyChanged(nameof(EditArmorClass));
        OnPropertyChanged(nameof(EditArmorType));
        OnPropertyChanged(nameof(EditProficiencyGroup));
        OnPropertyChanged(nameof(EditDamage));
        OnPropertyChanged(nameof(EditDamageType));
        OnPropertyChanged(nameof(EditVersatileDamage));
        OnPropertyChanged(nameof(EditDefaultBoosts));
        OnPropertyChanged(nameof(EditWeaponProperties));
        OnPropertyChanged(nameof(EditBoostsOnEquipMainHand));
        OnPropertyChanged(nameof(EditBoostsOnEquipOffHand));
        OnPropertyChanged(nameof(EditAtlasIconKey));
        OnPropertyChanged(nameof(ShowArmorClass));
        OnPropertyChanged(nameof(IsArmor));
        OnPropertyChanged(nameof(IsWeapon));
        LoadPassivesFromArtifact();
    }

    private static Color GetRarityColor(string rarity) => Themes.ThemeBrushes.GetRarityColor(rarity);

    private static SolidColorBrush GetRarityBrush(string rarity) => Themes.ThemeBrushes.GetRarity(rarity);
}

/// <summary>
/// Wraps a single PassiveDefinition for editing in the UI.
/// </summary>
public partial class PassiveVM : ObservableObject
{
    public PassiveDefinition Passive { get; }
    private readonly ArtifactItemVM _parent;

    private string EditLang => _parent.GetEditingLang?.Invoke() ?? Loc.Instance.Lang;

    public static string[] PassivePropertyOptions { get; } =
    [
        "Highlighted", "IsHidden", "IsToggled", "ToggledDefaultOn",
        "OncePerTurn", "OncePerAttack", "OncePerShortRest", "OncePerLongRest", "OncePerCombat",
        "DisplayBoostInTooltip", "Temporary", "ToggledDefaultAddToHotbar", "ToggleForParty"
    ];

    public static string[] TriggerOptions { get; } = ParaTool.Core.Schema.BoostMapping.TriggerEvents.Keys.ToArray();
    public static string[] TriggerLabels => ParaTool.Core.Schema.BoostMapping.TriggerEvents.Values
        .Select(v =>
        {
            var parts = v.Split('/');
            return Localization.Loc.Instance.Lang == "ru" && parts.Length > 1
                ? parts[1].Trim() : parts[0].Trim();
        }).ToArray();

    public PassiveVM(PassiveDefinition passive, ArtifactItemVM parent)
    {
        Passive = passive;
        _parent = parent;
    }

    [ObservableProperty] private bool _isExpanded;

    public string Name
    {
        get
        {
            // Try localized name first, fallback to StatId
            var lang = EditLang;
            if (Passive.DisplayName.TryGetValue(lang, out var locName) && !string.IsNullOrEmpty(locName))
                return locName;
            if (Passive.DisplayName.TryGetValue("en", out var enName) && !string.IsNullOrEmpty(enName))
                return enName;
            return Passive.Name;
        }
    }

    public string StatName => Passive.Name;

    /// <summary>Radius of the aura this passive creates, or null when it is not an aura.</summary>
    private string? AuraRadius => PassiveAura.FindRadius(Passive.StatsFunctors, statusId =>
    {
        var own = _parent.Artifact.Statuses.FirstOrDefault(
            st => st.Name.Equals(statusId, StringComparison.OrdinalIgnoreCase));
        return own != null ? own.AuraRadius
            : Controls.BoostBlocksEditor.GlobalResolver?.Resolve(statusId, "AuraRadius");
    });

    public bool IsAura => AuraRadius != null;

    public string AuraText => AuraRadius is { } r ? $"{Loc.Instance.LblStatusAura} {r}" : "";

    /// <summary>True if passive has localized content to show in preview.</summary>
    public bool HasVisibleLoca => !string.IsNullOrWhiteSpace(EditDisplayName) || !string.IsNullOrWhiteSpace(EditDescription);

    public string EditDisplayName
    {
        get => GetLang(Passive.DisplayName);
        set
        {
            if (GetLang(Passive.DisplayName) == (value ?? "")) return;
            SetLang(Passive.DisplayName, value);
            Passive.DisplayNameEdited = true;
            _parent.RecordEdit();
            // Auto-generate StatId from human name if creating new
            if (string.IsNullOrEmpty(Passive.Name) || Passive.Name.StartsWith("Passive_New"))
            {
                var transliterated = Transliterator.ToLatin((value ?? "").Trim());
                var cleaned = System.Text.RegularExpressions.Regex.Replace(transliterated, @"[^a-zA-Z0-9\s]", "");
                var parts = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Passive.Name = parts.Length > 0
                    ? "Passive_" + string.Join("_", parts.Select(p => char.ToUpper(p[0]) + (p.Length > 1 ? p[1..] : "")))
                    : "Passive_" + Guid.NewGuid().ToString("N")[..8];
                // A passive deleted earlier under the same name left a tombstone; this card is back.
                _parent.Artifact.RemovedPassives.RemoveAll(n => n.Equals(Passive.Name, StringComparison.OrdinalIgnoreCase));
            }
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(HasVisibleLoca));
            OnPropertyChanged();
        }
    }

    public string EditDescription
    {
        get => GetLang(Passive.Description);
        set
        {
            if (GetLang(Passive.Description) == (value ?? "")) return;
            SetLang(Passive.Description, value);
            Passive.DescriptionEdited = true;
            _parent.RecordEdit();
            OnPropertyChanged(nameof(HasVisibleLoca));
            OnPropertyChanged();
        }
    }

    public string EditDescriptionParams
    {
        get => Passive.DescriptionParams;
        set { Passive.DescriptionParams = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditProperties
    {
        get => Passive.Properties;
        set
        {
            Passive.Properties = value ?? "";
            _parent.RecordEdit();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasVisibleLoca));
        }
    }

    public string EditBoostContext
    {
        get => Passive.BoostContext;
        set { Passive.BoostContext = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditBoosts
    {
        get => Passive.Boosts;
        set { Passive.Boosts = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditBoostConditions
    {
        get => Passive.BoostConditions;
        set { Passive.BoostConditions = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditStatsFunctorContext
    {
        get => Passive.StatsFunctorContext;
        set { Passive.StatsFunctorContext = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditConditions
    {
        get => Passive.Conditions;
        set { Passive.Conditions = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditStatsFunctors
    {
        get => Passive.StatsFunctors;
        set
        {
            Passive.StatsFunctors = value ?? "";
            _parent.RecordEdit();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAura));
            OnPropertyChanged(nameof(AuraText));
        }
    }

    public string? EditIcon
    {
        get => Passive.Icon;
        set { Passive.Icon = value; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    private string GetLang(Dictionary<string, string> dict)
    {
        var lang = EditLang;
        if (dict.TryGetValue(lang, out var v) && !string.IsNullOrEmpty(v)) return v;
        if (dict.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
        return "";
    }

    private void SetLang(Dictionary<string, string> dict, string? value)
    {
        dict[EditLang] = value ?? "";
    }
}

/// <summary>
/// Wraps a single SpellDefinition card for editing. Visuals are not on the card — they stay
/// inherited from the spell it was cloned from.
/// </summary>
public partial class SpellVM : ObservableObject
{
    public SpellDefinition Spell { get; }
    private readonly ArtifactItemVM _parent;

    private string EditLang => _parent.GetEditingLang?.Invoke() ?? Loc.Instance.Lang;

    private static string[] ValueList(string name) =>
        ParaTool.Core.Schema.StatsSchema.Instance.GetValueList(name)?.Values.ToArray() ?? [];

    public static string[] SchoolOptions { get; } = ValueList("SpellSchool");
    public static string[] CooldownOptions { get; } = ValueList("CooldownType");
    public static string[] FlagOptions { get; } = ValueList("SpellFlagList");

    public SpellVM(SpellDefinition spell, ArtifactItemVM parent, SpellVM? container = null)
    {
        Spell = spell;
        _parent = parent;
        Container = container;
        foreach (var variant in spell.Variants)
            Variants.Add(new SpellVM(variant, parent, this));
        RefreshCreatures();
    }

    /// <summary>The container card this variant belongs to; null for a card of its own.</summary>
    public SpellVM? Container { get; }
    public bool IsVariant => Container != null;

    /// <summary>Cards for the variants of a container spell, where its effects live.</summary>
    public ObservableCollection<SpellVM> Variants { get; } = [];
    public bool HasVariants => Variants.Count > 0;

    /// <summary>
    /// The variant cards while this card is open. A container can have 32 variants, each a full
    /// card, so they are not built until the container is expanded.
    /// </summary>
    public ObservableCollection<SpellVM>? ShownVariants => IsExpanded ? Variants : null;

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ShownVariants));

    internal IEnumerable<SpellVM> WithVariants() => Variants.Prepend(this);

    [ObservableProperty] private bool _isExpanded;

    public string Name
    {
        get
        {
            var lang = EditLang;
            if (Spell.DisplayName.TryGetValue(lang, out var n) && !string.IsNullOrEmpty(n)) return n;
            if (Spell.DisplayName.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
            return Spell.UsingBase ?? Spell.Name;
        }
    }

    /// <summary>The spell the card was cloned from (tooltip).</summary>
    public string StatName => Spell.UsingBase ?? Spell.Name;
    public string SpellType => Spell.SpellType;

    /// <summary>Unlocked by a passive on this item (with its condition) instead of on equip.</summary>
    public bool GrantThroughPassive
    {
        get => _parent.GrantPassivesFor(Spell).Count > 0;
        set
        {
            if (GrantThroughPassive == value) return;
            _parent.SetSpellGrantedThroughPassive(this, value);
        }
    }

    /// <summary>Listed in the item's granted spells, so whoever equips the item gets it.</summary>
    public bool GrantOnEquip
    {
        get => _parent.IsSpellGrantedOnEquip(Spell);
        set
        {
            if (GrantOnEquip == value) return;
            _parent.SetSpellGrantedOnEquip(this, value);
        }
    }

    /// <summary>Granted by this item somehow — a card the player will actually see in game.</summary>
    public bool IsGranted => !IsVariant && (GrantOnEquip || GrantThroughPassive);

    internal void NotifyGrantChanged()
    {
        OnPropertyChanged(nameof(GrantThroughPassive));
        OnPropertyChanged(nameof(GrantOnEquip));
        OnPropertyChanged(nameof(IsGranted));
    }

    public bool EditOriginal
    {
        get => Spell.EditOriginal;
        set
        {
            if (Spell.EditOriginal == value) return;
            Spell.EditOriginal = value;
            _parent.RecordEdit();
            OnPropertyChanged();
        }
    }

    public string EditDisplayName
    {
        get => GetLang(Spell.DisplayName);
        set
        {
            if (GetLang(Spell.DisplayName) == (value ?? "")) return;
            SetLang(Spell.DisplayName, value);
            Spell.DisplayNameEdited = true;
            _parent.RecordEdit();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Name));
        }
    }

    public string EditDescription
    {
        get => GetLang(Spell.Description);
        set
        {
            if (GetLang(Spell.Description) == (value ?? "")) return;
            SetLang(Spell.Description, value);
            Spell.DescriptionEdited = true;
            _parent.RecordEdit();
            OnPropertyChanged();
        }
    }

    public string EditDescriptionParams
    {
        get => Spell.DescriptionParams;
        set { Spell.DescriptionParams = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditIcon
    {
        get => Spell.Icon ?? "";
        set { Spell.Icon = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); _parent.RecordEdit(); RefreshIcon(); }
    }

    /// <summary>The icon's hotbar tile, from the icon library.</summary>
    public Avalonia.Media.Imaging.WriteableBitmap? IconBitmap => Services.IconLibraryService.Current?.Thumb(Spell.Icon);
    public bool HasIcon => IconBitmap != null;

    internal void SetIcon(string? icon)
    {
        icon = string.IsNullOrWhiteSpace(icon) ? null : icon.Trim();
        if (Spell.Icon == icon) return;
        Spell.Icon = icon;
        _parent.RecordEdit();
        RefreshIcon();
    }

    internal void RefreshIcon()
    {
        OnPropertyChanged(nameof(EditIcon));
        OnPropertyChanged(nameof(IconBitmap));
        OnPropertyChanged(nameof(HasIcon));
    }

    public string EditLevel
    {
        get => Spell.Level ?? "";
        set { Spell.Level = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditSpellSchool
    {
        get => Spell.SpellSchool ?? "";
        set { Spell.SpellSchool = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    // A container's cost and cooldown carry over to the variants that had the same value: the cast
    // spends the variant's, and most variants write their own copy of the container's.
    public string EditUseCosts
    {
        get => Spell.UseCosts;
        set
        {
            value ??= "";
            if (Spell.UseCosts == value) return;
            foreach (var v in Variants.Where(v => v.Spell.UseCosts == Spell.UseCosts))
            {
                v.Spell.UseCosts = value;
                v.OnPropertyChanged(nameof(EditUseCosts));
            }
            Spell.UseCosts = value;
            _parent.RecordEdit();
            OnPropertyChanged();
        }
    }

    public string EditCooldown
    {
        get => Spell.Cooldown;
        set
        {
            value ??= "";
            if (Spell.Cooldown == value) return;
            foreach (var v in Variants.Where(v => v.Spell.Cooldown == Spell.Cooldown))
            {
                v.Spell.Cooldown = value;
                v.OnPropertyChanged(nameof(EditCooldown));
            }
            Spell.Cooldown = value;
            _parent.RecordEdit();
            OnPropertyChanged();
        }
    }

    /// <summary>The casting requirements the drum offers; "—" is any time.</summary>
    public static readonly string[] RequirementOptions = ["—", "Combat", "!Combat", "!Immobile"];

    /// <summary>The options, plus the card's own value when the drum has no row for it.</summary>
    public string[] RequirementItems =>
        RequirementOptions.Contains(EditRequirements) ? RequirementOptions : [.. RequirementOptions, EditRequirements];

    /// <summary>
    /// When the spell can be cast. Shown trimmed (AMP writes "Combat " as often as "Combat"); left
    /// alone, the field compiles exactly as inherited.
    /// </summary>
    public string EditRequirements
    {
        get => string.IsNullOrWhiteSpace(Spell.Requirements) ? "—" : Spell.Requirements.Trim();
        set
        {
            value = value is null or "—" ? "" : value.Trim();
            if ((Spell.Requirements ?? "").Trim() == value) return;
            foreach (var v in Variants.Where(v => (v.Spell.Requirements ?? "").Trim() == (Spell.Requirements ?? "").Trim()))
            {
                v.Spell.Requirements = value;
                v.OnPropertyChanged(nameof(EditRequirements));
            }
            Spell.Requirements = value;
            _parent.RecordEdit();
            OnPropertyChanged();
        }
    }

    public string EditTargetRadius
    {
        get => Spell.TargetRadius ?? "";
        set { Spell.TargetRadius = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditAreaRadius
    {
        get => Spell.AreaRadius ?? "";
        set { Spell.AreaRadius = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditSpellRoll
    {
        get => Spell.SpellRoll ?? "";
        set { Spell.SpellRoll = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditSpellSuccess
    {
        get => Spell.SpellSuccess ?? "";
        set { Spell.SpellSuccess = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); RefreshCreatures(); }
    }

    public string EditSpellFail
    {
        get => Spell.SpellFail ?? "";
        set { Spell.SpellFail = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); RefreshCreatures(); }
    }

    public string EditSpellProperties
    {
        get => Spell.SpellProperties;
        set { Spell.SpellProperties = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); RefreshCreatures(); }
    }

    // === Summoned creatures ===

    /// <summary>One row per creature a Summon() in this card spawns.</summary>
    public ObservableCollection<SummonVM> Creatures { get; } = [];
    public bool HasCreatures => Creatures.Count > 0;

    internal IEnumerable<string> SummonedTemplates() =>
        new[] { Spell.SpellProperties, Spell.SpellSuccess, Spell.SpellFail }
            .SelectMany(ArtifactCompiler.SummonedTemplates)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    internal void RefreshCreatures()
    {
        var uuids = SummonedTemplates().ToList();
        if (uuids.SequenceEqual(Creatures.Select(c => c.TemplateUuid), StringComparer.OrdinalIgnoreCase))
            return;
        Creatures.Clear();
        foreach (var uuid in uuids)
            Creatures.Add(new SummonVM(uuid, this, _parent));
        OnPropertyChanged(nameof(HasCreatures));
    }

    /// <summary>Points the card's Summon() calls at another creature.</summary>
    internal void ReplaceCreature(string oldUuid, string newUuid)
    {
        if (oldUuid.Equals(newUuid, StringComparison.OrdinalIgnoreCase)) return;
        string? Swap(string? v) => v?.Replace(oldUuid, newUuid, StringComparison.OrdinalIgnoreCase);
        Spell.SpellProperties = Swap(Spell.SpellProperties) ?? "";
        Spell.SpellSuccess = Swap(Spell.SpellSuccess);
        Spell.SpellFail = Swap(Spell.SpellFail);
        _parent.DropUnusedSummons();
        _parent.RecordEdit();
        OnPropertyChanged(nameof(EditSpellProperties));
        OnPropertyChanged(nameof(EditSpellSuccess));
        OnPropertyChanged(nameof(EditSpellFail));
        RefreshCreatures();
    }

    public string EditTargetConditions
    {
        get => Spell.TargetConditions;
        set { Spell.TargetConditions = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    public string EditSpellFlags
    {
        get => Spell.SpellFlags;
        set { Spell.SpellFlags = value ?? ""; _parent.RecordEdit(); OnPropertyChanged(); }
    }

    private string GetLang(Dictionary<string, string> dict)
    {
        var lang = EditLang;
        if (dict.TryGetValue(lang, out var v) && !string.IsNullOrEmpty(v)) return v;
        if (dict.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
        return "";
    }

    private void SetLang(Dictionary<string, string> dict, string? value)
    {
        dict[EditLang] = value ?? "";
    }
}

/// <summary>
/// A creature a spell card summons. Editing it makes a copy (its own template and Character
/// entry) that the item's spells spawn instead; model and behaviour stay the original's.
/// </summary>
public partial class SummonVM : ObservableObject
{
    private readonly SpellVM _spell;
    private readonly ArtifactItemVM _item;

    /// <summary>The creature template the spell's Summon() names.</summary>
    public string TemplateUuid { get; }

    public SummonVM(string templateUuid, SpellVM spell, ArtifactItemVM item)
    {
        TemplateUuid = templateUuid;
        _spell = spell;
        _item = item;
    }

    private string EditLang => _item.GetEditingLang?.Invoke() ?? Loc.Instance.Lang;
    private Core.Services.SummonTemplateIndex.Entry? Known => Core.Services.SummonTemplateIndex.Find(TemplateUuid);

    public SummonDefinition? Summon => _item.Artifact.Summons
        .LastOrDefault(s => s.ParentTemplateUuid.Equals(TemplateUuid, StringComparison.OrdinalIgnoreCase));

    public bool IsEdited => Summon != null;
    public bool CanEdit => !IsEdited && Known != null;

    public string CreatureName
    {
        get
        {
            if (Summon is { DisplayNameEdited: true } s)
            {
                if (s.DisplayName.TryGetValue(EditLang, out var n) && !string.IsNullOrEmpty(n)) return n;
                if (s.DisplayName.TryGetValue("en", out var en) && !string.IsNullOrEmpty(en)) return en;
            }
            return Known is { } k ? Core.Services.SummonTemplateIndex.DisplayName(k, EditLang) : TemplateUuid;
        }
    }

    public string CreatureTip => Known is { } k ? $"{k.Stats} · {TemplateUuid}" : TemplateUuid;

    private static string[]? _creatureOptions;

    /// <summary>"Name (Stats) uuid" for every known creature — the uuid is read back from the end.</summary>
    public static string[] CreatureOptions => _creatureOptions ??= Core.Services.SummonTemplateIndex.All
        .Select(e => $"{Core.Services.SummonTemplateIndex.DisplayName(e, Loc.Instance.Lang)} ({e.Stats}) {e.TemplateUuid}")
        .ToArray();

    public string ReplaceWith
    {
        get => "";
        set
        {
            var uuid = value?.Trim().Split(' ').LastOrDefault();
            if (string.IsNullOrEmpty(uuid) || Core.Services.SummonTemplateIndex.Find(uuid) == null) return;
            _spell.ReplaceCreature(TemplateUuid, uuid);
        }
    }

    public string EditName
    {
        get => Summon is { } s ? (s.DisplayName.TryGetValue(EditLang, out var n) && !string.IsNullOrEmpty(n) ? n : s.DisplayName.GetValueOrDefault("en") ?? "") : "";
        set
        {
            if (Summon is not { } s || EditName == (value ?? "")) return;
            s.DisplayName[EditLang] = value ?? "";
            s.DisplayNameEdited = true;
            _item.RecordEdit();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CreatureName));
        }
    }

    private string GetStat(string key) => Summon?.Stats.GetValueOrDefault(key) ?? "";

    /// <summary>Numbers left empty go back to inheriting; lists may be cleared on purpose.</summary>
    private void SetStat(string key, string? value, bool keepEmpty = false, [System.Runtime.CompilerServices.CallerMemberName] string? prop = null)
    {
        if (Summon is not { } s) return;
        var v = value?.Trim() ?? "";
        if (v.Length == 0 && !keepEmpty) s.Stats.Remove(key);
        else s.Stats[key] = v;
        _item.RecordEdit();
        OnPropertyChanged(prop);
    }

    public string EditLevel { get => GetStat("Level"); set => SetStat("Level", value); }
    public string EditVitality { get => GetStat("Vitality"); set => SetStat("Vitality", value); }
    public string EditArmor { get => GetStat("Armor"); set => SetStat("Armor", value); }
    public string EditStrength { get => GetStat("Strength"); set => SetStat("Strength", value); }
    public string EditDexterity { get => GetStat("Dexterity"); set => SetStat("Dexterity", value); }
    public string EditConstitution { get => GetStat("Constitution"); set => SetStat("Constitution", value); }
    public string EditIntelligence { get => GetStat("Intelligence"); set => SetStat("Intelligence", value); }
    public string EditWisdom { get => GetStat("Wisdom"); set => SetStat("Wisdom", value); }
    public string EditCharisma { get => GetStat("Charisma"); set => SetStat("Charisma", value); }
    public string EditPassives { get => GetStat("Passives"); set => SetStat("Passives", value, keepEmpty: true); }
    public string EditDefaultBoosts { get => GetStat("DefaultBoosts"); set => SetStat("DefaultBoosts", value, keepEmpty: true); }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}
