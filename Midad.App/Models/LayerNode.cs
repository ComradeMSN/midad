using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Midad.Engine;

namespace Midad.Models;

public enum LayerRole { EraFolder, EraMap, Occupation, Flags, Labels, Reference, Cities, Glow, Topography, Base, Folder }

public partial class LayerNode : ObservableObject
{
    public LayerNode(string name, LayerRole role, Color thumb, LayerNode? parent = null)
    {
        _name = name;
        _role = role;
        _thumbColor = thumb;
        Parent = parent;
        if (role == LayerRole.Topography) _blendMode = "Multiply";
        if (role == LayerRole.Reference) _opacity = 50;
    }

    /// <summary>The layer's pixels; null for an era folder.</summary>
    public TileBuffer? Pixels { get; set; }
    public bool IsRaster => Pixels != null;

    /// <summary>Small picture of the layer for the panel (null until first drawn, and for folders).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasThumbnail))] private Bitmap? _thumbnail;
    public bool HasThumbnail => Thumbnail != null;
    /// <summary>Pixels version the thumbnail was drawn from (-1 = never).</summary>
    public int ThumbVersion { get; set; } = -1;

    public LayerNode? Parent { get; set; }

    /// <summary>Stable id (saved), so an occupation layer can follow its map layer.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Occupation layers: the Id of the map layer they belong to (shown only when it is).</summary>
    public string? LinkId { get; set; }
    /// <summary>Marks the layer linked to the selected one in the panel.</summary>
    [ObservableProperty] private bool _isLinkHighlight;

    /// <summary>Occupation stripes drawn over this layer's flat colours (null = plain layer).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsStriped))] private StripeStyle? _stripes;
    public bool IsStriped => Stripes != null;

    /// <summary>Live Border Glow settings (Glow layers only; created when needed).</summary>
    public GlowSettings? Glow { get; set; }

    /// <summary>
    /// The placed flags of a Flags layer made by the Flag tool (per the user: one Flags layer per era holds all its
    /// flags), bottom first; the layer's pixels are drawn from them. Null for other layers.
    /// </summary>
    public List<PlacedFlag>? PlacedFlags { get; set; }
    public bool IsFlag => PlacedFlags != null;

    /// <summary>A Labels layer's labels (Text tool); the layer's pixels are drawn from them. Null for other layers.</summary>
    public List<MapLabel>? Labels { get; set; }

    /// <summary>Scratch value for importers (not saved, not shown).</summary>
    public object? Tag { get; set; }
    public ObservableCollection<LayerNode> Children { get; } = new();

    [ObservableProperty] private string _name;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Icon), nameof(IsEra), nameof(IsFolder), nameof(IsContainer), nameof(RoleSuffix), nameof(IconTip), nameof(IsGlow))] private LayerRole _role;
    public bool IsGlow => Role == LayerRole.Glow;
    /// <summary>A Flags layer whose flags belong to another year than its era's (per the user: a small update button shows).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFlagUpdate))] private string? _flagUpdateTip;
    public bool HasFlagUpdate => FlagUpdateTip != null;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EyeIcon), nameof(EyeTip), nameof(EyeOpacity))] private bool _isVisible = true;

    partial void OnIsVisibleChanged(bool value) { OnPropertyChanged(nameof(ListedInPanel)); NotifyChildrenEyes(); }

    private void NotifyChildrenEyes()
    {
        foreach (var c in Children)
        {
            c.OnPropertyChanged(nameof(EyeTip));
            c.OnPropertyChanged(nameof(EyeOpacity));
            c.OnPropertyChanged(nameof(HiddenByParent));
            c.OnPropertyChanged(nameof(ListedInPanel));
            c.NotifyChildrenEyes();
        }
    }

    /// <summary>Like GIMP: switched on, but not drawn because a folder above it is hidden (eye drawn faded).</summary>
    public bool HiddenByParent
    {
        get
        {
            for (var p = Parent; p != null; p = p.Parent) if (!p.IsVisible) return true;
            return false;
        }
    }

    /// <summary>"Only shown layers" filter of the panel (per the user).</summary>
    public static bool OnlyShown { get; private set; }
    public static event Action? OnlyShownChanged;
    public static void SetOnlyShown(bool on) { OnlyShown = on; OnlyShownChanged?.Invoke(); }
    public bool ListedInPanel => !OnlyShown || (IsVisible && !HiddenByParent);
    public void RaiseListed() => OnPropertyChanged(nameof(ListedInPanel));

    public double EyeStroke => Group == 0 ? 1.25 : 1.75;
    /// <summary>Faded when hidden, and when on but hidden by its folder (per the user, both grey-ish).</summary>
    public double EyeOpacity => !IsVisible || HiddenByParent ? 0.4 : 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LockIcon), nameof(LockTip))] private bool _isLocked;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ModeTag), nameof(HasModeTag), nameof(ModeBrush))] private string _blendMode = "Normal";
    [ObservableProperty] private double _opacity = 100;
    [ObservableProperty] private bool _isEditing;

    /// <summary>One-at-a-time group (0 = none): showing one layer of a group hides the others.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(GroupBrush), nameof(HasGroup), nameof(GroupTip), nameof(EyeBrush), nameof(BarBrush), nameof(EyeStroke))] private int _group;
    public bool HasGroup => Group != 0;
    private static readonly string[] GroupColors = ["#E0A030", "#4FB0E0", "#D05AA0", "#60C060", "#B080F0", "#E06050"];
    public IBrush GroupBrush => new SolidColorBrush(Color.Parse(Group == 0 ? "#3D3D3D" : GroupColors[(Group - 1) % GroupColors.Length]));
    public string IconTip => IsContainer
        ? $"{(IsEra ? "Era" : "Folder")}: open / fold it with the arrow on the left. Painting with it selected goes to its top shown map layer"
        : $"{RoleName} layer: double-click to change its type";
    public string RoleName => Role switch
    {
        LayerRole.EraMap => "Map",
        LayerRole.Topography => "Topography",
        _ => Role.ToString()
    };
    /// <summary>Per the user: the eye itself takes the group colour (no extra dot).</summary>
    public IBrush EyeBrush => Group == 0 ? new SolidColorBrush(Color.Parse("#D0D0D0")) : GroupBrush;
    /// <summary>The active-era bar on the left takes the group colour too.</summary>
    public IBrush BarBrush => Group == 0 ? new SolidColorBrush(Color.Parse("#5B9BD5")) : GroupBrush;
    public string GroupTip => $"Group {Group}: only one layer with this colour mark is shown at a time. Right-click to leave the group.";

    [ObservableProperty] private bool _isActiveEra;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IconTip))] private bool _isExpanded = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ThumbBrush))] private Color _thumbColor;

    public bool IsEra => Role == LayerRole.EraFolder;
    /// <summary>A plain folder made with "Group into Folder" (inside an era or the Global Stack).</summary>
    public bool IsFolder => Role == LayerRole.Folder;
    public bool IsContainer => IsEra || IsFolder;
    public IBrush ThumbBrush => new SolidColorBrush(ThumbColor);
    public Geometry EyeIcon => IsVisible ? Icons.Eye : Icons.EyeOff;
    public Geometry LockIcon => IsLocked ? Icons.Lock : Icons.Unlock;
    public string ModeTag => BlendMode;
    public bool HasModeTag => BlendMode != "Normal";
    private static readonly IBrush NormalTagBrush = new SolidColorBrush(Color.Parse("#6A6A6A"));
    private static readonly IBrush ModeTagBrush = new SolidColorBrush(Color.Parse("#8FB3D9"));
    public IBrush ModeBrush => HasModeTag ? ModeTagBrush : NormalTagBrush;
    public string EyeTip => IsVisible && HiddenByParent
        ? "Switched on, but not shown because its era / folder is hidden (faded eye, like GIMP). Click to hide it"
        : IsEra
        ? (IsVisible ? "Shown: click to hide this era" : "Hidden: click to show this era")
        : (IsVisible ? "Shown: click to hide this layer" : "Hidden: click to show this layer");
    public string LockTip => IsLocked ? "Locked: tools cannot change it. Click to unlock" : "Unlocked: click to lock, so tools cannot change it";

    public string RoleSuffix => Role switch
    {
        LayerRole.Reference => ".ref",
        LayerRole.Cities => ".geo",
        LayerRole.Glow => ".fx",
        LayerRole.Topography => ".topo",
        LayerRole.Occupation => ".occ",
        _ => ""
    };

    public Geometry Icon => IconFor(Role);

    /// <summary>The vector icon of a layer type (layer rows, the type menu).</summary>
    public static Geometry IconFor(LayerRole role) => role switch
    {
        LayerRole.EraFolder or LayerRole.Folder => Icons.Folder,
        LayerRole.Flags => Icons.Flag,
        LayerRole.Labels => Icons.Text,
        LayerRole.Reference => Icons.Reference,
        LayerRole.Cities => Icons.Pin,
        LayerRole.Glow => Icons.Glow,
        LayerRole.Occupation => Icons.Occupation,
        LayerRole.Topography => Icons.Topo,
        LayerRole.Base => Icons.Globe,
        _ => Icons.Layer
    };

    public LayerNode Clone(LayerNode? newParent)
    {
        var copy = new LayerNode(Name + " copy", Role, ThumbColor, newParent)
        {
            Pixels = Pixels?.Clone(),
            IsVisible = IsVisible,
            IsLocked = IsLocked,
            BlendMode = BlendMode,
            Opacity = Opacity,
            Group = Group,
            Stripes = Stripes,
            Glow = Glow?.Clone(),
            LinkId = LinkId,
            PlacedFlags = PlacedFlags?.Select(f => f.Copy()).ToList(),
            Labels = Labels?.Select(l => l.Copy()).ToList(),
        };
        foreach (var c in Children)
        {
            var cc = c.Clone(copy);
            cc.Name = c.Name;
            copy.Children.Add(cc);
        }
        return copy;
    }
}
