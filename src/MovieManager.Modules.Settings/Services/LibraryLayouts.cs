using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using MovieManager.Modules.Settings.Models;
using MovieManager.Localization;

namespace MovieManager.Modules.Settings.Services;

// Shared by the two catalog pages and the live settings preview. IDs are never translated.
public static class LibraryLayouts
{
    public sealed record Layout(string Id, double Width, double ImageHeight, string Mode = "Vertical", string Panel = "Wrap", string Group = "", int Columns = 0, double Radius = -1, bool Summary = false, bool Extra = false, string Sort = "", bool Descending = false);
    public static IReadOnlyList<Layout> Movies { get; } = new Layout[] {
        new("Grid",168,226), new("List",660,82,"Horizontal","List"), new("Masonry",185,240,"Mosaic"),
        new("Carousel",190,260,"Vertical","Row"), new("Compact",115,145), new("LargeGallery",248,330),
        new("Details",760,100,"Horizontal","List",Extra:true), new("PosterWall",145,215,"Image",Radius:0),
        new("Cinematic",360,202,"Overlay",Extra:true), new("HorizontalCards",350,160,"Horizontal"),
        new("MovieShelf",150,215,"Shelf"), new("Mosaic",220,240,"Mosaic"), new("Minimal",150,205,"Minimal"),
        new("CoverFlow",220,300,"Cover","Row"), new("NetflixStyle",220,125,"Overlay","Row","Genre"),
        new("PlexStyle",190,260,"Overlay"), new("Magazine",540,215,"Horizontal",Summary:true,Extra:true),
        new("BentoGrid",245,180,"Mosaic",Extra:true), new("Timeline",660,90,"Horizontal","List","Year",Extra:true),
        new("GenreGroups",160,220,"Vertical","Wrap","Genre"), new("BackdropGallery",320,180,"Backdrop"),
        new("Filmstrip",155,105,"Filmstrip","Row"),
        new("AppleTVStyle",380,210,"Overlay","Wrap","Genre",Summary:true),
        new("DisneyStyle",220,300,"Vertical","Row","Genre"),
        new("PrimeCinema",360,190,"Backdrop","Row","Genre"),
        new("KodiStyle",840,220,"Horizontal","List",Summary:true,Extra:true),
        new("IMDbStyle",680,160,"Horizontal","List",Summary:true,Extra:true),
        new("LetterboxStyle",130,185,"Vertical","Wrap","RatingBand"),
        new("WideCoverFlow",340,190,"Cover","Row"),
        new("FanGallery",180,250,"Fan","Row"),
        new("CardStack",190,250,"Stack","Wrap"),
        new("DVDCollection",150,215,"DVD","Wrap"),
        new("BlurayCollection",170,210,"Bluray","Wrap"),
        new("VHSCollection",125,230,"VHS","Wrap"),
        new("TicketCards",350,105,"Ticket","Wrap",Extra:true),
        new("HeroBanner",900,280,"Overlay","List",Summary:true,Extra:true),
        new("DecadeGroups",175,220,"Vertical","Wrap","Decade"),
        new("CountryGroups",175,220,"Vertical","Wrap","Country"),
        new("RatingGroups",190,260,"Vertical","Wrap","RatingBand",Extra:true),
        new("AlphabeticalIndex",620,76,"Horizontal","List","Initial"),
        new("RecentAdditions",175,230,"Vertical","Wrap","AddedMonth",Sort:"Added",Descending:true),
        new("YearRows",200,260,"Vertical","Row","Year"),
        new("WatchStatusGroups",180,230,"Vertical","Wrap","Status"),
        new("TopRated",650,100,"Horizontal","List",Extra:true,Sort:"ImdbRating",Descending:true),
        new("RuntimeGroups",175,215,"Vertical","Wrap","RuntimeBand"),
        new("LandscapeList",720,145,"WideHorizontal","List",Summary:true),
        new("DoubleColumn",320,280,"Vertical","Wrap",Columns:2,Summary:true),
        new("PosterContactSheet",95,135,"Image","Wrap",Columns:8,Radius:0),
        new("WatchlistRows",220,140,"Overlay","Row","Status"),
        new("CustomLayout",180,245,"Vertical","Wrap",Summary:true,Extra:true)
    };
    public static IReadOnlyList<Layout> People { get; } = new Layout[] {
        new("Cards",175,190), new("Compact",112,95), new("Portraits",150,120,"Circle"),
        new("List",660,64,"Horizontal","List"), new("LargeCards",238,285), new("Table",750,66,"Table","List"),
        new("HorizontalCards",340,125,"Horizontal"), new("FaceWall",112,125,"Image",Radius:0),
        new("CinematicGallery",260,300,"Overlay"), new("Minimal",140,160,"Minimal"), new("Mosaic",215,210,"Mosaic"),
        new("RoleGroups",175,190,"Vertical","Wrap","PrimaryRole"), new("BiographyCards",360,155,"Horizontal",Summary:true,Extra:true),
        new("Magazine",540,230,"Horizontal",Summary:true,Extra:true), new("BentoGrid",230,170,"Mosaic",Extra:true),
        new("CelebritySpotlight",420,320,"Horizontal",Summary:true), new("Polaroid",172,155,"Polaroid",Radius:0),
        new("AlphabeticalGroups",155,175,"Vertical","Wrap","Initial"), new("PortraitCarousel",195,240,"Circle","Row"),
        new("FilmCredits",600,65,"Credits","List","PrimaryRole",Extra:true),
        new("IMDbPeople",650,140,"Horizontal","List",Summary:true,Extra:true),
        new("TMDBPeople",190,250,"Vertical","Wrap",Extra:true),
        new("CelebrityWall",220,285,"Overlay","Wrap"),
        new("PortraitSpotlight",450,420,"Vertical","List",Summary:true,Extra:true),
        new("BiographyMagazine",680,250,"Horizontal","List",Summary:true,Extra:true),
        new("BusinessCards",360,125,"Identity","Wrap",Extra:true),
        new("ContactSheet",98,120,"Image","Wrap",Columns:8,Radius:0),
        new("HexagonGallery",155,145,"Hexagon"),
        new("DiamondGrid",170,170,"Diamond"),
        new("PortraitCoverFlow",220,290,"Cover","Row"),
        new("FloatingCards",210,245,"Stack"),
        new("FilmographySummary",560,180,"Filmography","List",Extra:true),
        new("CareerCredits",660,90,"Credits","List","PrimaryRole",Extra:true,Sort:"MovieCount",Descending:true),
        new("BirthdayMonths",170,190,"Vertical","Wrap","BirthMonth"),
        new("BirthplaceGroups",175,195,"Vertical","Wrap","Birthplace"),
        new("AgeGroups",175,195,"Vertical","Wrap","AgeBand"),
        new("ProfessionGroups",190,210,"Vertical","Row","PrimaryRole"),
        new("CreditLeaders",500,110,"Filmography","List",Extra:true,Sort:"CreditCount",Descending:true),
        new("DirectorShowcase",300,250,"Horizontal","Wrap","PrimaryRole",Summary:true),
        new("RecentlyAdded",180,205,"Vertical","Wrap","AddedMonth",Sort:"Added",Descending:true),
        new("CustomProfileLayout",180,210,"Vertical","Wrap",Summary:true,Extra:true),
        new("MissingIMDbGroups",220,215,"Vertical","Wrap","ImdbGroup",Extra:true),
        new("BirthYearGroups",175,205,"Vertical","Wrap","BirthYear"),
        new("NameIndex",550,65,"Credits","List","Initial"),
        new("TallPortraits",160,280,"Vertical"),
        new("WideBiography",760,180,"WideHorizontal","List",Summary:true),
        new("RoleContactSheet",95,115,"Image","Wrap","PrimaryRole",Radius:0),
        new("PortraitRows",160,180,"Circle","Row","Initial"),
        new("TwinPortraits",320,290,"Vertical","Wrap",Columns:2,Summary:true),
        new("NameCards",300,90,"Identity","Wrap",Extra:true)
    };
    public static Layout Get(bool people, string id) => (people ? People : Movies).FirstOrDefault(x => x.Id == id) ?? (people ? People[0] : Movies[0]);
    public static double Size(string size) => size switch { "ExtraSmall" => .62, "Small" => .8, "Large" => 1.2, "ExtraLarge" => 1.45, _ => 1 };
    private static FrameworkElementFactory Element(Type t) => new(t);
    private static FrameworkElementFactory Text(string path, bool heading = false, int lines = 1, string? format = null)
    {
        var t = Element(typeof(TextBlock));
        t.SetBinding(TextBlock.TextProperty, new Binding(path) { StringFormat = format, TargetNullValue = "—" });
        t.SetResourceReference(TextBlock.ForegroundProperty, heading ? "TextPrimary" : "TextSecondary");
        t.SetValue(TextBlock.FontSizeProperty, heading ? 14d : 11d);
        if (heading) t.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        t.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        t.SetValue(TextBlock.TextWrappingProperty, lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap);
        if (lines > 1) t.SetValue(FrameworkElement.MaxHeightProperty, lines * 17d);
        t.SetValue(FrameworkElement.MarginProperty, new Thickness(0,2,0,2));
        return t;
    }
    private static ItemsPanelTemplate Panel(string mode, int columns = 0)
    {
        var p = Element(mode == "Wrap" && columns > 0 ? typeof(UniformGrid) : mode == "Wrap" ? typeof(WrapPanel) : typeof(StackPanel));
        if (mode == "Wrap" && columns > 0) p.SetValue(UniformGrid.ColumnsProperty, columns);
        if (mode == "Row") p.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        return new ItemsPanelTemplate(p);
    }
    public static IReadOnlyList<string> CardThemes { get; } = new string[] { "Cinema", "Minimal", "Warm", "Noir", "Emerald", "Vibrant", "Classic", "Ocean", "RoseGold", "Purple", "Nord", "GoldFrame", "SilverFrame", "CopperFrame", "Crimson", "Mint", "Lavender", "Sapphire", "Amber", "Peach", "Slate", "Graphite", "Olive", "Teal", "Coral", "Ice", "Plum", "Lime", "Indigo", "Sepia" };
    private static Color? CardColor(string theme) => theme switch {
        "Warm" => Color.FromRgb(0xBE,0x6E,0x3C),
        "Noir" => Color.FromRgb(0x5A,0x5A,0x64),
        "Emerald" => Color.FromRgb(0x14,0xA0,0x5A),
        "Vibrant" => Color.FromRgb(0xDC,0x41,0xA0),
        "Classic" => Color.FromRgb(0xBE,0x9B,0x46),
        "Ocean" => Color.FromRgb(0x23,0x8C,0xD7),
        "RoseGold" => Color.FromRgb(0xDC,0x87,0x91),
        "Purple" => Color.FromRgb(0x87,0x4B,0xD7),
        "Nord" => Color.FromRgb(0x6E,0x9B,0xC8),
        "GoldFrame" => Color.FromRgb(0xD4,0xAB,0x58),
        "SilverFrame" => Color.FromRgb(0xBC,0xC7,0xD1),
        "CopperFrame" => Color.FromRgb(0xB8,0x73,0x33),
        "Crimson" => Color.FromRgb(0xB6,0x38,0x50),
        "Mint" => Color.FromRgb(0x3C,0xBF,0x9A),
        "Lavender" => Color.FromRgb(0xB3,0x9D,0xDB),
        "Sapphire" => Color.FromRgb(0x52,0x7C,0xE0),
        "Amber" => Color.FromRgb(0xE3,0xA3,0x2E),
        "Peach" => Color.FromRgb(0xEF,0x98,0x75),
        "Slate" => Color.FromRgb(0x7D,0x8E,0xA5),
        "Graphite" => Color.FromRgb(0x77,0x77,0x77),
        "Olive" => Color.FromRgb(0x8D,0xA4,0x4F),
        "Teal" => Color.FromRgb(0x15,0x9D,0x9C),
        "Coral" => Color.FromRgb(0xFF,0x76,0x6C),
        "Ice" => Color.FromRgb(0x88,0xCF,0xEF),
        "Plum" => Color.FromRgb(0xAD,0x64,0x94),
        "Lime" => Color.FromRgb(0x9C,0xCB,0x45),
        "Indigo" => Color.FromRgb(0x64,0x64,0xC9),
        "Sepia" => Color.FromRgb(0xA8,0x8A,0x60), _ => null
    };
    private static Brush? ThemeBrush(string theme) => theme == "Minimal" ? Brushes.Transparent : CardColor(theme) is Color c ? new SolidColorBrush(Color.FromArgb(45,c.R,c.G,c.B)) : null;
    private static Geometry Shape(string mode, double w, double h)
    {
        var points = mode == "Hexagon" ? new[] { new Point(w*.5,0),new Point(w,h*.25),new Point(w,h*.75),new Point(w*.5,h),new Point(0,h*.75),new Point(0,h*.25) } : new[] { new Point(w*.5,0),new Point(w,h*.5),new Point(w*.5,h),new Point(0,h*.5) };
        var g = new StreamGeometry(); using (var ctx = g.Open()) { ctx.BeginFigure(points[0],true,true); ctx.PolyLineTo(points.Skip(1).ToArray(),true,false); } g.Freeze(); return g;
    }
    public static DataTemplate Template(Layout l, AppSettings s, bool people)
    {
        double scale = Size(s.PosterSize), width = l.Width*scale, h = l.ImageHeight*scale;
        bool horizontal = l.Mode is "Horizontal" or "Credits" or "Table" or "Ticket" or "Identity" or "Filmography" or "WideHorizontal";
        bool overlay = l.Mode == "Overlay";
        bool imageOnly = l.Mode == "Image";
        var root = Element(typeof(Border)); root.Name = "LayoutCard";
        root.SetValue(FrameworkElement.WidthProperty,width);
        root.SetValue(Border.CornerRadiusProperty,new CornerRadius(l.Radius >= 0 ? l.Radius : Math.Clamp(s.CardCornerRadius,0,32)));
        root.SetValue(Border.PaddingProperty,new Thickness(imageOnly ? 0 : l.Mode == "Polaroid" ? 10 : 6));
        root.SetValue(Border.BorderThicknessProperty,new Thickness(imageOnly ? 0 : l.Mode == "Filmstrip" ? 3 : 1));
        root.SetResourceReference(Border.BorderBrushProperty,"BorderColor");
        var cardTheme = people ? s.PeopleCardTheme : s.PosterCardTheme;
        var tint = ThemeBrush(cardTheme);
        if (CardColor(cardTheme) is Color frame) root.SetValue(Border.BorderBrushProperty,new SolidColorBrush(frame));
        if (cardTheme.EndsWith("Frame",StringComparison.Ordinal)) root.SetValue(Border.BorderThicknessProperty,new Thickness(3));
        if (l.Mode is "DVD" or "Bluray" or "VHS") { root.SetValue(Border.BorderThicknessProperty,new Thickness(8,3,3,3)); root.SetValue(Border.BorderBrushProperty,l.Mode == "Bluray" ? Brushes.SteelBlue : Brushes.DimGray); }
        if (l.Mode == "Ticket") root.SetValue(Border.BorderThicknessProperty,new Thickness(1,1,5,1));
        if (tint is null) root.SetResourceReference(Border.BackgroundProperty,"SurfaceHover"); else root.SetValue(Border.BackgroundProperty,tint);
        root.SetValue(UIElement.OpacityProperty,Math.Clamp(s.CardOpacity,.3,1));
        if (s.CardShadow > 0) root.SetValue(UIElement.EffectProperty,new DropShadowEffect { BlurRadius=12, ShadowDepth=2, Opacity=Math.Clamp(s.CardShadow,0,1) });
        root.SetValue(UIElement.RenderTransformOriginProperty,new Point(.5,.5));
        if (s.CardTooltips) root.SetBinding(FrameworkElement.ToolTipProperty,new Binding(people?"DisplayName":"Title"));
        var content = Element(overlay ? typeof(Grid) : typeof(DockPanel));
        root.AppendChild(content);
        var picture = Element(typeof(Border)); picture.Name = "LayoutPhoto";
        double photoWidth = horizontal ? (l.Mode == "WideHorizontal" ? Math.Min(width*.46,h*1.78) : Math.Min(width*.34,h*.76)) : Math.Max(24,width- (imageOnly ? 0 : 16));
        if (l.Mode == "Circle") photoWidth = Math.Min(photoWidth,h);
        picture.SetValue(FrameworkElement.WidthProperty,photoWidth);
        picture.SetValue(FrameworkElement.HeightProperty,l.Mode == "Circle" ? photoWidth : h);
        picture.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        picture.SetValue(Border.CornerRadiusProperty,new CornerRadius(l.Mode == "Circle" ? photoWidth/2 : Math.Min(12,Math.Max(0,s.CardCornerRadius))));
        picture.SetResourceReference(Border.BackgroundProperty,"AccentSoftBrush");
        if (l.Mode is "Hexagon" or "Diamond") picture.SetValue(UIElement.ClipProperty,Shape(l.Mode,photoWidth,h));
        var image = Element(typeof(Border));
        image.SetBinding(Border.BackgroundProperty,new Binding(people ? "ProfilePath" : ((l.Mode is "Backdrop" or "Overlay" or "Filmstrip" or "WideHorizontal") && l.Id != "PlexStyle" ? "WidePath" : "PosterPath")) { Converter = new ArtworkBrushConverter() });
        image.SetValue(Border.CornerRadiusProperty,new CornerRadius(l.Mode == "Circle" ? photoWidth/2 : Math.Min(12,Math.Max(0,s.CardCornerRadius))));
        var visual = Element(typeof(Grid));
        var placeholder = Element(typeof(TextBlock)); placeholder.SetValue(TextBlock.TextProperty,people?"♙":"🎬"); placeholder.SetValue(TextBlock.FontSizeProperty,28d);
        placeholder.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center); placeholder.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center); placeholder.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondary");
        visual.AppendChild(placeholder); visual.AppendChild(image);
        if (!people) { var badge = Text("Top250BadgeText"); badge.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Top); badge.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Right); badge.SetValue(TextBlock.ForegroundProperty,Brushes.Gold); badge.SetValue(TextBlock.BackgroundProperty, new SolidColorBrush(Color.FromArgb(185,0,0,0))); visual.AppendChild(badge); }
        picture.AppendChild(visual);
        if (!overlay) picture.SetValue(DockPanel.DockProperty,horizontal ? Dock.Left : Dock.Top);
        content.AppendChild(picture);
        if (!imageOnly) {
            var info = Element(typeof(StackPanel)); info.SetValue(FrameworkElement.MarginProperty,new Thickness(horizontal?10:3,4,3,2));
            if (overlay) { info.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Bottom); info.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty,"Surface"); }
            if (s.CardShowTitle) info.AppendChild(Text(people?"DisplayName":"Title",true));
            if (l.Mode != "Minimal") {
                if (s.CardShowYear) info.AppendChild(Text(people?"BirthDate":"Year"));
                if (s.CardShowGenre) info.AppendChild(Text(people?"Roles":"Genre"));
                if (s.CardShowRating && !people) info.AppendChild(Text("Rating",format:"★ {0:0.0}"));
                if (people) info.AppendChild(Text("ImdbStatus")); else if (l.Extra || l.Id == "Grid") info.AppendChild(Text("Status"));
                if (l.Extra) info.AppendChild(Text(people?"MovieCount":"OriginalTitle"));
                if (l.Mode == "Identity") { info.AppendChild(Text("OriginalName")); info.AppendChild(Text("Birthplace")); }
                if (l.Mode == "Filmography") { info.AppendChild(Text("KnownFor")); info.AppendChild(Text("CreditCount",format:"{0}")); }
                if (!people && (l.Id is "IMDbStyle" or "TopRated")) info.AppendChild(Text("ImdbRating",format:"IMDb ★ {0:0.0}"));
                if (l.Summary) info.AppendChild(Text(people?"Biography":"Overview",lines:5));
            }
            if (l.Mode == "Shelf" || l.Mode == "Filmstrip") { var bar = Element(typeof(Border)); bar.SetValue(FrameworkElement.HeightProperty,6d); bar.SetResourceReference(Border.BackgroundProperty,"AccentBrush"); info.AppendChild(bar); }
            content.AppendChild(info);
        }
        if(l.Mode == "Cover") root.SetValue(UIElement.RenderTransformProperty,new SkewTransform(0,-5));
        if(l.Mode == "Fan") root.SetValue(UIElement.RenderTransformProperty,new RotateTransform(-7));
        if(l.Mode == "Stack") root.SetValue(UIElement.EffectProperty,new DropShadowEffect {BlurRadius=1,ShadowDepth=6,Direction=315,Opacity=.65});
        var template = new DataTemplate { VisualTree=root };
        if(l.Mode == "Mosaic") { var feature = new DataTrigger { Binding=new Binding("Featured"), Value=true }; feature.Setters.Add(new Setter(FrameworkElement.HeightProperty,h*1.35,"LayoutPhoto")); feature.Setters.Add(new Setter(FrameworkElement.WidthProperty,width*1.35,"LayoutCard")); template.Triggers.Add(feature); }
        if(s.CardHoverZoom) { var trigger = new Trigger { Property=UIElement.IsMouseOverProperty, Value=true, SourceName="LayoutCard" }; trigger.Setters.Add(new Setter(UIElement.RenderTransformProperty,new ScaleTransform(1.035,1.035),"LayoutCard")); template.Triggers.Add(trigger); }
        return template;
    }
    public static void Apply(ItemsControl control, Layout l, AppSettings s, bool people)
    {
        control.ItemTemplate = Template(l,s,people);
        control.ItemsPanel = Panel(l.Panel,Math.Clamp(s.CardColumns > 0 ? s.CardColumns : l.Columns,0,12));
        control.GroupStyle.Clear();
        var view = control.ItemsSource == null ? null : CollectionViewSource.GetDefaultView(control.ItemsSource);
        if (view?.CanGroup == true) {
            using (view.DeferRefresh()) {
                view.GroupDescriptions.Clear();
                if (view.CanSort) { view.SortDescriptions.Clear(); if (l.Group.Length > 0) view.SortDescriptions.Add(new System.ComponentModel.SortDescription(l.Group,l.Descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending)); if (l.Sort.Length > 0 && l.Sort != l.Group) view.SortDescriptions.Add(new System.ComponentModel.SortDescription(l.Sort,l.Descending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending)); }
                if (l.Group.Length > 0) view.GroupDescriptions.Add(new PropertyGroupDescription(l.Group));
            }
        }
        if (l.Group.Length > 0) {
            var header = Text("Name",true); header.SetValue(FrameworkElement.MarginProperty,new Thickness(6,14,6,6));
            control.GroupStyle.Add(new GroupStyle { HeaderTemplate=new DataTemplate { VisualTree=header }, Panel=Panel(l.Panel,Math.Clamp(s.CardColumns > 0 ? s.CardColumns : l.Columns,0,12)) });
            control.ItemsPanel = Panel("List");
        }
        var container = control is ListView ? typeof(ListViewItem) : typeof(ListBoxItem);
        var style = new Style(container);
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(l.Mode=="Image" ? 0 : Math.Clamp(s.CardSpacing,0,30)/2)));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Center));
        control.ItemContainerStyle=style;
        ScrollViewer.SetHorizontalScrollBarVisibility(control,l.Panel=="Row" || l.Panel=="List" ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(control,ScrollBarVisibility.Auto);
    }
    private sealed class ArtworkBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path)) return Brushes.Transparent;
            try { var img = new System.Windows.Media.Imaging.BitmapImage(); img.BeginInit(); img.UriSource=new Uri(path,UriKind.RelativeOrAbsolute); img.DecodePixelWidth=540; img.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; img.EndInit(); return new ImageBrush(img){ Stretch=Stretch.UniformToFill }; } catch { return Brushes.Transparent; }
        }
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
    }
}
