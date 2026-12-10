using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using MovieManager.Localization;

namespace MovieManager.Modules.Settings.Services;

// A real WPF Viewport3D with bounded artwork loading and selection synchronized to the
// existing catalog. The regular list remains available for search, multi-selection and editing.
public sealed class CoverGallery3D : UserControl
{
    private readonly Viewport3D _viewport=new(){Height=235,ClipToBounds=true};
    private readonly TextBlock _title=new(){TextTrimming=TextTrimming.CharacterEllipsis,FontSize=15,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center};
    private readonly PerspectiveCamera _camera=new(new Point3D(0,0,9),new Vector3D(0,0,-1),new Vector3D(0,1,0),53);
    private readonly Dictionary<Model3D,object> _hits=new();
    private readonly Dictionary<string,BitmapSource> _cache=new(StringComparer.OrdinalIgnoreCase);
    private ListBox? _list;
    private Func<object,string?>? _image;
    private Func<object,string>? _caption;
    public CoverGallery3D()
    {
        var panel=new DockPanel();
        var footer=new DockPanel{Margin=new Thickness(6,4,6,4)};
        var previous=new Button{Content="Previous item",Padding=new Thickness(10,5,10,5)};
        var next=new Button{Content="Next item",Padding=new Thickness(10,5,10,5)};
        previous.Click+=(_,_)=>Move(-1);next.Click+=(_,_)=>Move(1);
        DockPanel.SetDock(previous,Dock.Left);DockPanel.SetDock(next,Dock.Right);
        footer.Children.Add(previous);footer.Children.Add(next);footer.Children.Add(_title);
        DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);panel.Children.Add(_viewport);
        var frame=new Border{Padding=new Thickness(6),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,0,0,8),Child=panel};
        frame.SetResourceReference(Border.BackgroundProperty,"SidebarBackground");frame.SetResourceReference(Border.BorderBrushProperty,"BorderColor");frame.BorderThickness=new Thickness(1);
        _title.SetResourceReference(TextBlock.ForegroundProperty,"TextPrimary");LocalizationRuntime.SetPreserveText(_title,true);
        _viewport.Camera=_camera;
        _viewport.SizeChanged+=(_,_)=>AdjustCamera();
        _viewport.MouseLeftButtonDown+=SelectFromViewport;
        Content=frame; Visibility=Visibility.Collapsed;
        Loaded+=(_,_)=>{LocalizationRuntime.Localize(this);Refresh();};
        IsVisibleChanged+=(_,_)=>Refresh();
    }
    public void Bind(ListBox list,Func<object,string?> image,Func<object,string> caption)
    {
        if(_list is not null)_list.SelectionChanged-=SelectionChanged;
        _list=list;_image=image;_caption=caption;list.SelectionChanged+=SelectionChanged;
    }
    private void SelectionChanged(object sender,SelectionChangedEventArgs e)=>Refresh();
    private void AdjustCamera()
    {
        double distance=Math.Max(8,_viewport.ActualWidth/Math.Max(1,_viewport.ActualHeight)*2.65);
        _camera.Position=new Point3D(0,0,distance);
    }
    private void Move(int delta)
    {
        if(_list is null || _list.Items.Count==0)return;
        _list.SelectedIndex=Math.Clamp(Math.Max(0,_list.SelectedIndex)+delta,0,_list.Items.Count-1);
        if(_list.SelectedItem is not null)_list.ScrollIntoView(_list.SelectedItem);
    }
    private void SelectFromViewport(object sender,MouseButtonEventArgs e)
    {
        if(_list is null)return;
        object? selected=null;
        VisualTreeHelper.HitTest(_viewport,null,result=>{
            if(result is RayMeshGeometry3DHitTestResult hit && _hits.TryGetValue(hit.ModelHit,out var item))
            {selected=item;return HitTestResultBehavior.Stop;}
            return HitTestResultBehavior.Continue;
        },new PointHitTestParameters(e.GetPosition(_viewport)));
        if(selected is not null){_list.SelectedItem=selected;_list.ScrollIntoView(selected);e.Handled=true;}
    }
    public void Refresh()
    {
        _viewport.Children.Clear();_hits.Clear();_title.Text="";
        if(Visibility!=Visibility.Visible || _list is null || _list.Items.Count==0)return;
        AdjustCamera();
        var center=Math.Max(0,_list.SelectedIndex);
        var group=new Model3DGroup();group.Children.Add(new AmbientLight(Colors.White));
        var start=Math.Max(0,center-2);var end=Math.Min(_list.Items.Count-1,center+2);
        for(var i=start;i<=end;i++)
        {
            var item=_list.Items[i];var offset=i-center;
            if(item is null)continue;
            var card=CreateCard(_image?.Invoke(item),offset);
            _hits[card]=item;group.Children.Add(card);
        }
        _viewport.Children.Add(new ModelVisual3D{Content=group});
        _title.Text=_caption?.Invoke(_list.Items[center])??"";
    }
    private GeometryModel3D CreateCard(string? path,int offset)
    {
        var mesh=new MeshGeometry3D
        {
            Positions=new Point3DCollection{new(-.77,-1.12,0),new(.77,-1.12,0),new(.77,1.12,0),new(-.77,1.12,0)},
            TextureCoordinates=new PointCollection{new(0,1),new(1,1),new(1,0),new(0,0)},
            TriangleIndices=new Int32Collection{0,1,2,0,2,3}
        };
        Brush brush=new SolidColorBrush(Color.FromRgb(75,88,106));
        if(LoadImage(path) is BitmapSource image)brush=new ImageBrush(image){Stretch=Stretch.UniformToFill};
        var material=new DiffuseMaterial(brush);
        var model=new GeometryModel3D(mesh,material){BackMaterial=material};
        var transforms=new Transform3DGroup();
        var scale=offset==0?1.08:.92;
        transforms.Children.Add(new ScaleTransform3D(scale,scale,scale));
        transforms.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0,1,0),offset==0?0:-Math.Sign(offset)*36)));
        transforms.Children.Add(new TranslateTransform3D(offset*1.48,0,offset==0?.35:-Math.Abs(offset)*.28));
        model.Transform=transforms;return model;
    }
    private BitmapSource? LoadImage(string? path)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(path))return null;
            if(_cache.TryGetValue(path,out var existing))return existing;
            if(!File.Exists(path))return null; // Never fetch remote URLs from a catalog preview.
            using var stream=File.OpenRead(path);
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.DecodePixelWidth=256;bitmap.DecodePixelHeight=384;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();
            if(_cache.Count>=20)_cache.Clear();_cache[path]=bitmap;return bitmap;
        }
        catch{return null;}
    }
}
