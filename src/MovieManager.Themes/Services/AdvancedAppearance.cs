using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MovieManager.Themes;

/// <summary>Independent presentation presets. Zero leaves the original controls unchanged.</summary>
public static class AdvancedAppearance
{
    public sealed record Group(string Id, string Label, string[] Families, string[] Variants)
    {
        public int Count => Families.Length * Variants.Length;
        public string Choice(int id) => id == 0 ? "Original appearance" : $"{Families[(id-1)/Variants.Length]} · {Variants[(id-1)%Variants.Length]}";
    }
    private static readonly string[] Densities = { "Compact", "Small", "Standard", "Large", "Extra large" };
    private static readonly string[] Intensities = { "Subtle", "Medium", "Strong", "Very strong", "Maximum" };
    public static IReadOnlyList<Group> Groups { get; } = new Group[] {
        new("MovieDetails", "Movie detail design", new[]{"Poster then text / story first", "Poster then text / facts first", "Text then poster / story first", "Text then poster / facts first"}, Densities),
        new("PersonDetails", "Person detail design", new[]{"Portrait first / biography first", "Portrait first / credits first", "Portrait last / biography first", "Portrait last / credits first"}, Densities),
        new("Metadata", "Metadata preview design", new[]{"Tabs above", "Tabs below", "Tabs beside"}, Densities),
        new("Gallery", "Artwork gallery design", new[]{"Gallery grid", "Gallery list", "Large gallery", "Gallery strip"}, Densities),
        new("Dashboard", "Dashboard design", new[]{"Balanced dashboard", "Collection emphasis", "Activity emphasis", "Storage emphasis"}, Densities),
        new("Sidebar", "Navigation design", new[]{"Navigation narrow", "Navigation balanced", "Navigation wide"}, Densities),
        new("Toolbar", "Toolbar design", new[]{"Toolbar standard", "Toolbar reversed"}, Densities),
        new("Tables", "Table design", new[]{"No grid lines", "Horizontal grid lines", "Full grid lines"}, Densities),
        new("Buttons", "Button design", new[]{"Square buttons", "Rounded buttons", "Pill buttons"}, Densities),
        new("Icons", "Navigation icon set", new[]{"Geometric symbols", "Outline symbols", "Cinema symbols", "Letter monograms", "Navigation numbers"}, new[]{"Plain icons", "Accent icons", "Framed icons"}),
        new("Hover", "Button hover effect", new[]{"Fade", "Zoom", "Lift", "Tilt"}, Intensities),
        new("Transitions", "Page transition", new[]{"Fade", "Slide", "Zoom"}, new[]{"Fast", "Quick", "Normal", "Slow", "Gentle"}),
        new("Ratings", "Rating badge design", new[]{"Square rating badge", "Rounded rating badge", "Pill rating badge"}, Densities),
        new("Awards", "Awards table design", new[]{"No grid lines", "Horizontal grid lines", "Full grid lines"}, Densities),
        new("Player", "Playback controls design", new[]{"Compact playback", "Spacious playback"}, Densities),
    };
    private static Dictionary<string,int> _values = new(StringComparer.Ordinal);
    private static bool _animations = true;
    private static bool _initialized;
    private static readonly List<WeakReference<FrameworkElement>> Tracked = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> Seen = new();
    private static readonly ConditionalWeakTable<FrameworkElement, List<Action>> Undo = new();
    private static readonly ConditionalWeakTable<Button, HoverState> HoverStates = new();
    private sealed class HoverState { public Transform? Original; public Transform? Active; public Point Origin; }
    public static int Get(string key) => _values.TryGetValue(key, out var n) ? n : 0;
    public static Dictionary<string,int> Normalize(Dictionary<string,int>? source)
    {
        var result = new Dictionary<string,int>(StringComparer.Ordinal);
        foreach (var g in Groups) result[g.Id] = source is not null && source.TryGetValue(g.Id,out int n) && n >= 0 && n <= g.Count ? n : 0;
        return result;
    }
    public static void Configure(Dictionary<string,int>? source, bool animations)
    {
        _values = Normalize(source); _animations = animations;
        if (Application.Current is not null)
        {
            var button = Get("Buttons");
            Application.Current.Resources["AdvancedButtonCorner"] = new CornerRadius(button == 0 ? 8 : ((button-1)/5) switch { 0 => 0, 1 => 6 + (button-1)%5*2, _ => 22 + (button-1)%5*3 });
        }
        if (!_initialized)
        {
            _initialized = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
            EventManager.RegisterClassHandler(typeof(UserControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
            EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
            EventManager.RegisterClassHandler(typeof(Button), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
            EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseEnterEvent, new MouseEventHandler(OnEnter));
            EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseLeaveEvent, new MouseEventHandler(OnLeave));
        }
        for (var i=Tracked.Count-1;i>=0;i--)
        {
            if (!Tracked[i].TryGetTarget(out var element)) { Tracked.RemoveAt(i); continue; }
            if (element.IsLoaded) Apply(element);
        }
    }
    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || !ReferenceEquals(sender,e.OriginalSource)) return;
        if (element is not Button && element is not DataGrid && element.GetType().Name is not ("MovieDetailsWindow" or "PersonDetailsWindow" or "MetadataImportPreviewWindow" or "CinemaHubView" or "MainWindow" or "PlaybackWindow" or "AwardsReviewWindow")) return;
        if (!Seen.TryGetValue(element,out _)) { Seen.Add(element,new object()); Tracked.Add(new(element)); }
        Apply(element);
    }
    private static T? Find<T>(FrameworkElement root,string name) where T:class => root.FindName(name) as T;
    private static void Change(FrameworkElement owner, DependencyObject? target, DependencyProperty property, object value)
    {
        if (target is null) return;
        var old = target.GetValue(property);
        Undo.GetOrCreateValue(owner).Add(() => target.SetCurrentValue(property,old));
        target.SetCurrentValue(property,value);
    }
    private static void Restore(FrameworkElement owner)
    {
        if (!Undo.TryGetValue(owner,out var actions)) return;
        for (var i=actions.Count-1;i>=0;i--) actions[i]();
        actions.Clear();
    }
    private static int Family(int n) => (n-1)/5;
    private static int Variant(int n) => (n-1)%5;
    private static double Scale(int n) => new[]{.82,.92,1.0,1.1,1.22}[Variant(n)];
    public static double GalleryScale(int n) => n<=0?1:new[]{.7,.85,1.0,1.15,1.35}[Variant(n)];
    public static int GalleryFamily(int n) => Family(n);
    private static void SwapColumns(FrameworkElement owner, Grid? grid, FrameworkElement? first, FrameworkElement? second)
    {
        if (grid is null || first is null || second is null || grid.ColumnDefinitions.Count!=2) return;
        var a=grid.ColumnDefinitions[0]; var b=grid.ColumnDefinitions[1]; var aw=a.Width; var bw=b.Width;
        Change(owner,a,ColumnDefinition.WidthProperty,bw); Change(owner,b,ColumnDefinition.WidthProperty,aw);
        var ca=Grid.GetColumn(first); var cb=Grid.GetColumn(second);
        Change(owner,first,Grid.ColumnProperty,cb); Change(owner,second,Grid.ColumnProperty,ca);
    }
    private static void Apply(FrameworkElement root)
    {
        Restore(root);
        if (root is Button button)
        {
            ResetHover(button);
            var n=Get("Buttons");
            if(n==0 || button.Name.EndsWith("NavButton",StringComparison.Ordinal)) return;
            var p=Variant(n); Change(root,button,Control.PaddingProperty,new Thickness(8+p*3,4+p*1.5,8+p*3,4+p*1.5));
            Change(root,button,FrameworkElement.MinHeightProperty,28d+p*4);
            Change(root,button,Control.FontWeightProperty,Family(n)==0?FontWeights.Normal:FontWeights.SemiBold);
            return;
        }
        if (root is DataGrid dg)
        {
            var n=(dg.Name is "AwardsGrid" or "DetailedAwardsGrid") && Get("Awards")!=0?Get("Awards"):Get("Tables");
            ApplyTable(root,dg,n); return;
        }
        switch(root.GetType().Name)
        {
            case "MovieDetailsWindow": Movie(root); break;
            case "PersonDetailsWindow": Person(root); break;
            case "MetadataImportPreviewWindow": Metadata(root); break;
            case "CinemaHubView": Dashboard(root); break;
            case "MainWindow": Shell(root); break;
            case "PlaybackWindow": Player(root); break;
            case "AwardsReviewWindow":
                var n=Get("Awards"); if(n>0) Change(root,Find<TextBlock>(root,"TitleText"),TextBlock.FontSizeProperty,20d+Variant(n)*3); break;
        }
    }
    private static void ApplyTable(FrameworkElement root,DataGrid grid,int n)
    {
        if(n==0)return;
        Change(root,grid,DataGrid.GridLinesVisibilityProperty,Family(n) switch { 0=>DataGridGridLinesVisibility.None, 1=>DataGridGridLinesVisibility.Horizontal, _=>DataGridGridLinesVisibility.All });
        // Keep auto-sized rows auto-sized; metadata cells can contain long descriptions and images.
        Change(root,grid,DataGrid.MinRowHeightProperty,22d+Variant(n)*6);
        Change(root,grid,DataGrid.ColumnHeaderHeightProperty,30d+Variant(n)*7);
        Change(root,grid,Control.FontSizeProperty,11d+Variant(n));
    }
    private static void Movie(FrameworkElement r)
    {
        var n=Get("MovieDetails");
        if(n>0)
        {
            var s=Scale(n); var family=Family(n);
            Change(r,Find<RowDefinition>(r,"AppearanceHeroRow"),RowDefinition.HeightProperty,new GridLength(Math.Round(270*s)));
            Change(r,Find<ColumnDefinition>(r,"AppearancePosterColumn"),ColumnDefinition.WidthProperty,new GridLength(Math.Round(178*s)));
            Change(r,Find<Border>(r,"AppearancePosterFrame"),FrameworkElement.WidthProperty,154*s);
            Change(r,Find<Border>(r,"AppearancePosterFrame"),FrameworkElement.HeightProperty,222*s);
            Change(r,Find<TextBlock>(r,"MovieTitle"),TextBlock.FontSizeProperty,Math.Round(36*s));
            Change(r,Find<Image>(r,"BackdropImage"),UIElement.OpacityProperty,.40+Variant(n)*.11);
            if(family>=2) SwapColumns(r,Find<Grid>(r,"AppearanceHeroGrid"),Find<Border>(r,"AppearancePosterFrame"),Find<StackPanel>(r,"AppearanceHeroText"));
            if(family%2==1) SwapColumns(r,Find<Grid>(r,"AppearanceDetailsGrid"),Find<StackPanel>(r,"AppearanceStory"),Find<StackPanel>(r,"AppearanceFacts"));
        }
        n=Get("Ratings");
        if(n>0)
        {
            foreach(var name in new[]{"ImdbRatingText","TmdbRatingText","RtCriticText","RtAudienceText"})
            {
                var text=Find<TextBlock>(r,name);
                if(text is null) continue;
                Change(r,text,TextBlock.FontSizeProperty,18d+Variant(n)*4);
                Change(r,text,FrameworkElement.HorizontalAlignmentProperty,Family(n)==0?HorizontalAlignment.Left:HorizontalAlignment.Center);
                if(text.Parent is StackPanel stack && stack.Parent is Border badge)
                {
                    Change(r,badge,Border.CornerRadiusProperty,new CornerRadius(Family(n)==0?0:Family(n)==1?10:30));
                    Change(r,badge,Border.PaddingProperty,new Thickness(9+Variant(n)*3));
                    Change(r,badge,Border.BorderThicknessProperty,new Thickness(Family(n)==0?1:2));
                    if (badge.TryFindResource("AccentBrush") is Brush accent) Change(r,badge,Border.BorderBrushProperty,accent);
                }
            }
        }
    }
    private static void Person(FrameworkElement r)
    {
        var n=Get("PersonDetails"); if(n==0)return;
        var s=Scale(n); var family=Family(n);
        Change(r,Find<ColumnDefinition>(r,"AppearancePortraitColumn"),ColumnDefinition.WidthProperty,new GridLength(150*s));
        Change(r,Find<Border>(r,"AppearancePortraitFrame"),FrameworkElement.WidthProperty,130*s);
        Change(r,Find<Border>(r,"AppearancePortraitFrame"),FrameworkElement.HeightProperty,160*s);
        Change(r,Find<TextBlock>(r,"PersonName"),TextBlock.FontSizeProperty,Math.Round(28*s));
        Change(r,Find<TextBlock>(r,"BiographyText"),FrameworkElement.MaxHeightProperty,65d+Variant(n)*20);
        if(family>=2)SwapColumns(r,Find<Grid>(r,"AppearancePortraitGrid"),Find<Border>(r,"AppearancePortraitFrame"),Find<StackPanel>(r,"AppearancePersonText"));
        if(family%2==1)
        {
            Change(r,Find<StackPanel>(r,"AppearanceBiography"),Grid.RowProperty,2);
            Change(r,Find<Grid>(r,"AppearanceCredits"),Grid.RowProperty,1);
            Change(r,Find<RowDefinition>(r,"AppearanceBiographyRow"),RowDefinition.HeightProperty,new GridLength(1,GridUnitType.Star));
            Change(r,Find<RowDefinition>(r,"AppearanceCreditsRow"),RowDefinition.HeightProperty,GridLength.Auto);
        }
    }
    private static void Metadata(FrameworkElement r)
    {
        var n=Get("Metadata"); if(n==0)return;
        var tabs=Find<TabControl>(r,"ImportSteps"); if(tabs is null)return;
        Change(r,tabs,TabControl.TabStripPlacementProperty,Family(n) switch { 0=>Dock.Top,1=>Dock.Bottom,_=>Dock.Left });
        foreach(var tab in tabs.Items.OfType<TabItem>())
        {
            Change(r,tab,Control.PaddingProperty,new Thickness(8+Variant(n)*3,5+Variant(n)*2,8+Variant(n)*3,5+Variant(n)*2));
            Change(r,tab,Control.FontSizeProperty,11d+Variant(n));
        }
    }
    private static void Dashboard(FrameworkElement r)
    {
        var n=Get("Dashboard"); if(n==0)return;
        var density=Variant(n); var family=Family(n);
        Change(r,Find<StackPanel>(r,"DashboardSectionsPanel"),FrameworkElement.MarginProperty,new Thickness(14+density*5));
        foreach(var name in new[]{"CollectionCard","SeriesCard","WatchTimeCard","StorageCard"})
        {
            var card=Find<Border>(r,name); if(card is null)continue;
            Change(r,card,Border.PaddingProperty,new Thickness(10+density*4));
            Change(r,card,Border.CornerRadiusProperty,new CornerRadius(6+density*5));
            Change(r,card,FrameworkElement.MinHeightProperty,80d+density*12);
        }
        // Adjust emphasis without reordering user's draggable cards.
        var emphasis=family switch { 1=>"MoviesValue",2=>"WatchHoursValue",3=>"StorageFreeValue",_=>"" };
        foreach(var name in new[]{"MoviesValue","SeriesValue","WatchHoursValue","StorageFreeValue"})
            Change(r,Find<TextBlock>(r,name),TextBlock.FontSizeProperty,(name==emphasis?34d:23d)+density*3);
        var grid=Find<Grid>(r,"OverviewSection");
        var target=family switch {1=>"CollectionCard",2=>"WatchTimeCard",3=>"StorageCard",_=>""};
        if(grid is not null && family>0 && Find<Border>(r,target) is Border preferred)
            for(int i=0;i<grid.ColumnDefinitions.Count;i++)Change(r,grid.ColumnDefinitions[i],ColumnDefinition.WidthProperty,new GridLength(i==Grid.GetColumn(preferred)?1.45:.85,GridUnitType.Star));
    }
    private static void Shell(FrameworkElement r)
    {
        var n=Get("Sidebar");
        if(n>0 && Find<Border>(r,"SidebarBorder") is Border side && side.Parent is Grid grid)
        {
            var col=Grid.GetColumn(side); if(col<grid.ColumnDefinitions.Count)
                Change(r,grid.ColumnDefinitions[col],ColumnDefinition.WidthProperty,new GridLength(188+Family(n)*42+Variant(n)*9));
        }
        var icons=Get("Icons");
        if(icons>0 && Find<Border>(r,"SidebarBorder") is Border nav) ApplyNavigationIcons(r,nav,icons);
        n=Get("Toolbar"); if(n==0)return;
        Change(r,Find<RowDefinition>(r,"AppearanceToolbarRow"),RowDefinition.HeightProperty,new GridLength(52+Variant(n)*9));
        Change(r,Find<Border>(r,"AppearanceToolbar"),Border.PaddingProperty,new Thickness(12+Variant(n)*4,6+Variant(n),12+Variant(n)*4,6+Variant(n)));
        var title=Find<StackPanel>(r,"AppearanceToolbarTitle"); var tag=Find<Border>(r,"AppearanceToolbarTag");
        if(Family(n)==1 && title is not null && tag is not null && title.Parent is Grid inner)
        {
            // Use a flexible column for the title even when the badge is on the leading side.
            Change(r,inner.ColumnDefinitions[2],ColumnDefinition.WidthProperty,GridLength.Auto);
            Change(r,inner.ColumnDefinitions[3],ColumnDefinition.WidthProperty,new GridLength(1,GridUnitType.Star));
            Change(r,title,Grid.ColumnProperty,3); Change(r,tag,Grid.ColumnProperty,2);
            Change(r,title,FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Right);
            Change(r,title,FrameworkElement.MarginProperty,new Thickness(12,0,0,0));
        }
    }
    private static IEnumerable<Button> NavigationButtons(DependencyObject parent)
    {
        foreach(var item in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if(item is Button button && button.Name.EndsWith("NavButton",StringComparison.Ordinal)) yield return button;
            else foreach(var nested in NavigationButtons(item)) yield return nested;
        }
    }
    private static void ApplyNavigationIcons(FrameworkElement owner,Border sidebar,int n)
    {
        int pack=(n-1)/3, style=(n-1)%3, index=0;
        string[][] symbols={new[]{"◆","■","●","▲","▰","◈","✦","◇"},new[]{"◇","□","○","△","▱","◉","☆","⊕"},new[]{"▣","▶","♫","▤","◷","★","✧","⚙"},new[]{"H","M","P","L","T","S","A","C"}};
        foreach(var button in NavigationButtons(sidebar).ToList())
        {
            var original=button.Content;
            if(original is not string && original is not TextBlock)continue;
            var name=button.Name;
            var category=name.Contains("Movies")||name.Contains("Series")?1:name.Contains("People")||name.Contains("Profiles")?2:name.Contains("Library")||name.Contains("Media")?3:name.Contains("Calendar")||name.Contains("Schedule")?4:name.Contains("Statistics")||name.Contains("Analytics")?5:name.Contains("Settings")||name.Contains("Admin")?7:name.Contains("CinemaHub")?0:6;
            var glyph=new TextBlock{Text=pack==4?(++index).ToString("00"):symbols[pack][category],FontFamily=new FontFamily("Segoe UI Symbol"),FontSize=style==2?12:15,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            MovieManager.Localization.LocalizationRuntime.SetPreserveText(glyph,true);
            if(style>0)glyph.SetResourceReference(TextBlock.ForegroundProperty,"AccentBrush");
            var frame=new Border{Width=27,Height=26,Margin=new Thickness(0,0,7,0),Child=glyph,CornerRadius=new CornerRadius(style==2?6:0)};
            if(style==2){frame.SetResourceReference(Border.BackgroundProperty,"AccentSoftBrush");frame.SetResourceReference(Border.BorderBrushProperty,"BorderColor");frame.BorderThickness=new Thickness(1);}
            button.Content=null;
            var label=original as TextBlock??new TextBlock{Text=(string)original,TextWrapping=TextWrapping.Wrap};
            var panel=new DockPanel{LastChildFill=true};DockPanel.SetDock(frame,Dock.Left);panel.Children.Add(frame);panel.Children.Add(label);button.Content=panel;
            Undo.GetOrCreateValue(owner).Add(()=>{if(ReferenceEquals(button.Content,panel)){button.Content=null;panel.Children.Clear();button.Content=original is string?label.Text:original;}});
        }
    }
    public static void BeforeShellLayout(Window window) => Restore(window);
    public static void RefreshShell(Window window) { if(window.IsLoaded) Apply(window); }
    private static void Player(FrameworkElement r)
    {
        var n=Get("Player"); if(n==0)return;
        var p=Variant(n); var f=Family(n);
        foreach(var name in new[]{"AppearanceTimelineFrame","AppearancePlaybackControls"})
        {
            Change(r,Find<Border>(r,name),Border.PaddingProperty,new Thickness(5+f*8+p*2));
            Change(r,Find<Border>(r,name),Border.CornerRadiusProperty,new CornerRadius(f==0?p*2:10+p*3));
        }
        Change(r,Find<Slider>(r,"TimelineSlider"),FrameworkElement.HeightProperty,14d+f*6+p*2);
    }
    private static void OnEnter(object sender,MouseEventArgs e)
    {
        if(sender is not Button button || !button.IsEnabled || !_animations || Get("Hover")==0) return;
        ResetHover(button);
        var n=Get("Hover"); var p=Variant(n); var state=HoverStates.GetValue(button,_=>new HoverState());
        if(Family(n)==0)
        {
            button.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1-(p+1)*.055,TimeSpan.FromMilliseconds(140))); return;
        }
        if(button.RenderTransform is not null && !button.RenderTransform.Value.IsIdentity)return;
        state.Original=button.RenderTransform; state.Origin=button.RenderTransformOrigin;
        button.RenderTransformOrigin=new Point(.5,.5);
        if(Family(n)==1)
        {
            var transform=new ScaleTransform(1,1); state.Active=transform; button.RenderTransform=transform;
            var anim=new DoubleAnimation(1,1.02+p*.012,TimeSpan.FromMilliseconds(150));
            transform.BeginAnimation(ScaleTransform.ScaleXProperty,anim);transform.BeginAnimation(ScaleTransform.ScaleYProperty,anim);
        }
        else if(Family(n)==2)
        {
            var transform=new TranslateTransform();state.Active=transform;button.RenderTransform=transform;
            transform.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,-1-p,TimeSpan.FromMilliseconds(140)));
        }
        else
        {
            var transform=new RotateTransform();state.Active=transform;button.RenderTransform=transform;
            transform.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,1+p*.6,TimeSpan.FromMilliseconds(140)));
        }
    }
    private static void OnLeave(object sender,MouseEventArgs e){ if(sender is Button b)ResetHover(b); }
    private static void ResetHover(Button b)
    {
        if(!HoverStates.TryGetValue(b,out var state))return;
        b.BeginAnimation(UIElement.OpacityProperty,null);
        if(state.Active is not null && ReferenceEquals(b.RenderTransform,state.Active)) { b.RenderTransform=state.Original??Transform.Identity; b.RenderTransformOrigin=state.Origin; }
        state.Active=null;
    }
    public static void AnimateModule(FrameworkElement? element)
    {
        var n=Get("Transitions"); if(element is null || !_animations || n==0)return;
        var ms=new[]{100,160,230,320,440}[Variant(n)];
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.15,1,TimeSpan.FromMilliseconds(ms)){FillBehavior=FillBehavior.Stop});
        if(Family(n)==0 || element.RenderTransform is not null && !element.RenderTransform.Value.IsIdentity)return;
        var old=element.RenderTransform;
        var oldOrigin=element.RenderTransformOrigin;
        Transform transform=Family(n)==1?new TranslateTransform():new ScaleTransform(1,1);
        element.RenderTransform=transform; element.RenderTransformOrigin=new Point(.5,.5);
        var anim=new DoubleAnimation(Family(n)==1?18:.94,Family(n)==1?0:1,TimeSpan.FromMilliseconds(ms)){FillBehavior=FillBehavior.Stop};
        anim.Completed+=(_,_)=>{if(ReferenceEquals(element.RenderTransform,transform)){element.RenderTransform=old??Transform.Identity;element.RenderTransformOrigin=oldOrigin;}};
        if(transform is TranslateTransform tr)tr.BeginAnimation(TranslateTransform.XProperty,anim);
        else if(transform is ScaleTransform sc){sc.BeginAnimation(ScaleTransform.ScaleXProperty,anim);sc.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(.94,1,TimeSpan.FromMilliseconds(ms)){FillBehavior=FillBehavior.Stop});}
    }
}
