using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MovieManager.Localization;
using MovieManager.Modules.People.Services;

namespace MovieManager.Modules.People.Views;

/// <summary>Actual shared local movie credits, never inferred personal or family relationships.</summary>
public sealed class PersonCollaborationMapWindow : Window
{
    private readonly Canvas _canvas=new(){Width=900,Height=480,FlowDirection=FlowDirection.LeftToRight};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
    private readonly int _personId;
    private readonly string _personName;
    public PersonCollaborationMapWindow(int personId,string name)
    {
        _personId=personId;_personName=name;
        Title=LocalizationService.Current.TranslateText("Collaboration map");Width=1020;Height=680;MinWidth=750;MinHeight=500;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty,"AppBackground");SetResourceReference(ForegroundProperty,"TextPrimary");
        var panel=new DockPanel{Margin=new Thickness(16)};
        var header=new StackPanel{Margin=new Thickness(8)};
        var title=new TextBlock{Text=Title,FontSize=24,FontWeight=FontWeights.Bold};
        header.Children.Add(title);header.Children.Add(_status);DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        var close=new Button{Content="Close",Padding=new Thickness(16,8,16,8),HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(8)};close.Click+=(_,_)=>Close();DockPanel.SetDock(close,Dock.Bottom);panel.Children.Add(close);
        panel.Children.Add(new Viewbox{Stretch=Stretch.Uniform,Child=_canvas});Content=panel;
        LocalizationRuntime.SetPreserveText(_status,true);
        Loaded+=async(_,_)=>{LocalizationRuntime.Localize(this);await LoadAsync();};
    }
    private async Task LoadAsync()
    {
        try
        {
            var all=await new PersonDiscoveryService().GetCollaboratorsAsync(_personId);
            var nodes=all.Take(8).ToList();_canvas.Children.Clear();
            _status.Text=nodes.Count==0?LocalizationService.Current.TranslateText("No shared local credits yet."):LocalizationService.Current.TranslateText("Shared local movie credits (up to eight collaborators). Select a person to view their profile.");
            const double cx=450,cy=240;
            for(int i=0;i<nodes.Count;i++)
            {
                var item=nodes[i];var angle=-Math.PI/2+i*2*Math.PI/nodes.Count;
                var x=cx+310*Math.Cos(angle);var y=cy+175*Math.Sin(angle);
                var line=new Line{X1=cx,Y1=cy,X2=x,Y2=y,StrokeThickness=1.5+Math.Min(6,item.SharedMovieCount)*.55};
                line.SetResourceReference(Shape.StrokeProperty,"AccentBrush");_canvas.Children.Add(line);
                var count=new TextBlock{Text=item.SharedMovieCount.ToString(),FontSize=15,FontWeight=FontWeights.Bold};
                count.SetResourceReference(TextBlock.ForegroundProperty,"TextPrimary");
                var badge=new Border{Child=count,Padding=new Thickness(5),CornerRadius=new CornerRadius(5)};badge.SetResourceReference(Border.BackgroundProperty,"SurfaceHover");Canvas.SetLeft(badge,cx+(x-cx)*.54-10);Canvas.SetTop(badge,cy+(y-cy)*.54-12);_canvas.Children.Add(badge);
                var label=new TextBlock{Text=item.Name,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,MaxHeight=50,TextTrimming=TextTrimming.CharacterEllipsis};LocalizationRuntime.SetPreserveText(label,true);
                var button=new Button{Width=140,Height=62,Content=label,ToolTip=$"{item.SharedMovieCount} · {item.SharedMovies}",Padding=new Thickness(5)};
                button.SetResourceReference(Control.BackgroundProperty,"Surface");button.SetResourceReference(Control.ForegroundProperty,"TextPrimary");button.SetResourceReference(Control.BorderBrushProperty,"AccentBrush");
                button.Click+=(_,_)=>new PersonDetailsWindow(item.PersonId){Owner=this}.ShowDialog();Canvas.SetLeft(button,x-70);Canvas.SetTop(button,y-31);Panel.SetZIndex(button,2);_canvas.Children.Add(button);
            }
            var centerText=new TextBlock{Text=_personName,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.Bold,FontSize=17};LocalizationRuntime.SetPreserveText(centerText,true);centerText.SetResourceReference(TextBlock.ForegroundProperty,"TextPrimary");
            var center=new Border{Width=168,Height=74,CornerRadius=new CornerRadius(18),Padding=new Thickness(8),Child=centerText,BorderThickness=new Thickness(2)};center.SetResourceReference(Border.BackgroundProperty,"SurfaceHover");center.SetResourceReference(Border.BorderBrushProperty,"AccentBrush");Canvas.SetLeft(center,cx-84);Canvas.SetTop(center,cy-37);Panel.SetZIndex(center,3);_canvas.Children.Add(center);
        }
        catch(Exception ex){_status.Text=ex.Message;}
    }
}
