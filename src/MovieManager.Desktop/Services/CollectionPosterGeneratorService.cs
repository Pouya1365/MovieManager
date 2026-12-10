using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Desktop.Services;

/// <summary>Renders a typographic collection poster as a local PNG without external image dependencies.</summary>
public sealed class CollectionPosterGeneratorService
{
    public async Task GenerateAsync(int profileId, int collectionId, string outputPath, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var collection = await db.MovieCollections.AsNoTracking()
            .Where(x => x.Id == collectionId && x.OwnerProfileId == profileId)
            .Select(x => new { x.Name, x.Description, Total = x.Movies.Count })
            .FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("Collection not found.");
        var titles = await (from item in db.CollectionMovies.AsNoTracking()
                            where item.MovieCollectionId == collectionId
                            join movie in db.Movies.AsNoTracking() on item.MovieId equals movie.Id
                            orderby item.SortOrder
                            select movie.TitleLocalized ?? movie.TitleOriginal).Take(18).ToListAsync(ct);

        const int width = 1080, height = 1350;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(12, 18, 32), Color.FromRgb(40, 25, 54), 35),
                null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(139, 92, 246)), null, new Rect(0, 0, width, 18));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), null, new Rect(58, 58, width - 116, height - 116));
            DrawText(dc, "MOVIEMANAGER COLLECTION", 24, Brushes.Plum, 82, 100, 900, true);
            DrawText(dc, collection.Name, 58, Brushes.White, 82, 175, 900, true);
            if (!string.IsNullOrWhiteSpace(collection.Description))
                DrawText(dc, collection.Description, 24, new SolidColorBrush(Color.FromRgb(205, 210, 225)), 84, 275, 900, false);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(139, 92, 246)), null, new Rect(84, 350, 160, 7));
            var y = 405d;
            var number = 1;
            foreach (var title in titles)
            {
                DrawText(dc, number.ToString("00", CultureInfo.InvariantCulture), 20,
                    new SolidColorBrush(Color.FromRgb(167, 139, 250)), 88, y, 55, true);
                DrawText(dc, title, 25, Brushes.White, 160, y - 2, 820, false);
                y += 46;
                number++;
            }
            DrawText(dc, $"{collection.Total} FILMS  ·  CURATED IN MOVIEMANAGER", 18,
                new SolidColorBrush(Color.FromRgb(180, 185, 205)), 84, 1210, 900, true);
            DrawText(dc, DateTime.Now.ToString("yyyy", CultureInfo.InvariantCulture), 20,
                new SolidColorBrush(Color.FromRgb(180, 185, 205)), 84, 1250, 900, false);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        await using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static void DrawText(DrawingContext dc, string text, double size, Brush brush,
        double x, double y, double maxWidth, bool bold)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
                bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, brush, 1.0)
        { MaxTextWidth = maxWidth, MaxTextHeight = 180, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(formatted, new Point(x, y));
    }
}
