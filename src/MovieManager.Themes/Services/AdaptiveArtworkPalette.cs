using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MovieManager.Themes;

/// <summary>Samples a bounded local image. Only the explicitly selected Artwork Palette theme is changed.</summary>
public static class AdaptiveArtworkPalette
{
    private static string? _lastPath;
    private static ResourceDictionary? _lastTheme;
    public static void Apply(string? path)
    {
        var resources=Application.Current?.Resources;
        if(resources is null)return;
        var theme=resources.MergedDictionaries.FirstOrDefault(x=>x.Source?.OriginalString.EndsWith("/ArtworkPalette.xaml",StringComparison.OrdinalIgnoreCase)==true);
        if(theme is null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))return;
        // Do not override an explicit design palette; only our own previous override is eligible.
        if(resources.Keys.Cast<object>().Contains("AppBackground") && !ReferenceEquals(theme,_lastTheme))return;
        if(ReferenceEquals(theme,_lastTheme) && string.Equals(path,_lastPath,StringComparison.OrdinalIgnoreCase) && resources.Keys.Cast<object>().Contains("AppBackground"))return;
        try
        {
            using var stream=File.OpenRead(path);
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.DecodePixelWidth=48;bitmap.DecodePixelHeight=48;bitmap.StreamSource=stream;bitmap.EndInit();
            var source=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
            var stride=source.PixelWidth*4;var buffer=new byte[stride*source.PixelHeight];source.CopyPixels(buffer,stride,0);
            double red=0,green=0,blue=0,weight=0;
            for(int i=0;i<buffer.Length;i+=4)
            {
                if(buffer[i+3]<128)continue;
                var b=buffer[i];var g=buffer[i+1];var r=buffer[i+2];
                var max=Math.Max(r,Math.Max(g,b));var min=Math.Min(r,Math.Min(g,b));
                if(max<36 || min>230)continue;
                double w=1+(max-min)/38d;red+=r*w;green+=g*w;blue+=b*w;weight+=w;
            }
            if(weight==0)return;
            var color=Color.FromRgb((byte)(red/weight),(byte)(green/weight),(byte)(blue/weight));
            Color Mix(Color a,Color b,double t)=>Color.FromRgb((byte)(a.R+(b.R-a.R)*t),(byte)(a.G+(b.G-a.G)*t),(byte)(a.B+(b.B-a.B)*t));
            var baseColor=Color.FromRgb(12,16,22);
            var accent=Mix(color,Colors.White,.55);
            void Set(string key,Color value,double opacity=1){var brush=new SolidColorBrush(value){Opacity=opacity};brush.Freeze();resources[key]=brush;}
            Set("AppBackground",Mix(baseColor,color,.13));Set("SidebarBackground",Mix(baseColor,color,.20));Set("Surface",Mix(baseColor,color,.27));Set("SurfaceHover",Mix(baseColor,color,.36));Set("BorderColor",Mix(baseColor,color,.53));Set("TextPrimary",Colors.White);Set("TextSecondary",Color.FromRgb(218,222,230));Set("AccentBrush",accent);Set("AccentSoftBrush",accent,.17);
            _lastPath=path;_lastTheme=theme;
        }
        catch{ /* Unreadable image: keep the existing palette. */ }
    }
    public static void ResetCache(){_lastTheme=null;_lastPath=null;}
}
