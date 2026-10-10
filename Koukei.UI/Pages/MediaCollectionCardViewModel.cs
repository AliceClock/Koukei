using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Koukei.Application.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Koukei.UI.Pages;

public sealed class MediaCollectionCardViewModel
{
    public MediaCollectionCardViewModel(
        MediaCollectionSummary collection,
        string countText)
    {
        Id = collection.Id;
        Kind = collection.Kind;
        Name = collection.Name;
        IndexNumber = collection.IndexNumber;
        CountText = countText;
        Overview = collection.Overview;
        PosterPath = collection.PosterPath;
        BackdropPath = collection.BackdropPath;
        BannerPath = collection.BannerPath;
        Glyph = collection.Kind is MediaCollectionKind.MusicAlbum or
            MediaCollectionKind.AudioBookSeries or
            MediaCollectionKind.Radio
                ? "\uE8D6"
                : "\uE8B2";
        ThumbnailSource = CreateThumbnail(
            collection.PosterPath,
            collection.ThumbnailPaths);
    }

    public Guid Id { get; }
    public MediaCollectionKind Kind { get; }
    public string Name { get; }
    public int? IndexNumber { get; }
    public string CountText { get; }
    public string? Overview { get; }
    public string? PosterPath { get; }
    public string? BackdropPath { get; }
    public string? BannerPath { get; }
    public bool IsCinematic =>
        Kind is MediaCollectionKind.MovieSeries or MediaCollectionKind.TvSeries;
    public double CardWidth => IsCinematic ? 176 : 220;
    public double ArtworkHeight => IsCinematic ? 264 : 124;
    public string Glyph { get; }
    public BitmapImage? ThumbnailSource { get; }
    public Visibility ThumbnailVisibility => ThumbnailSource is null
        ? Visibility.Collapsed
        : Visibility.Visible;
    public Visibility PlaceholderVisibility => ThumbnailSource is null
        ? Visibility.Visible
        : Visibility.Collapsed;

    internal static BitmapImage? CreateThumbnail(
        string? preferredPath,
        IReadOnlyList<string> paths,
        int decodePixelWidth = 480)
    {
        foreach (var path in new[] { preferredPath }.Concat(paths))
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            try
            {
                return new BitmapImage(new Uri(Path.GetFullPath(path)))
                {
                    DecodePixelWidth = decodePixelWidth
                };
            }
            catch
            {
            }
        }

        return null;
    }

    internal static BitmapImage? CreateThumbnail(IReadOnlyList<string> paths) =>
        CreateThumbnail(preferredPath: null, paths);
}
