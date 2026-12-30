using System;
using System.IO;
using System.Linq;
using NMaier.SimpleDlna.FileMediaServer;
using NMaier.SimpleDlna.Server;
using NMaier.SimpleDlna.Server.Comparers;
using NMaier.SimpleDlna.Server.Metadata;
using NMaier.SimpleDlna.Tests.Support;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace NMaier.SimpleDlna.Tests
{
  /// <summary>
  ///   Information and artwork that media managers such as Kodi keep in files
  ///   beside the media.
  /// </summary>
  public sealed class LocalMetadataTests : IDisposable
  {
    private const string MOVIE = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<movie>
  <title>The Film</title>
  <plot>Things happen.</plot>
  <runtime>95</runtime>
  <genre>Comedy</genre>
  <genre>Drama</genre>
  <director>Jane Doe</director>
  <actor><name>Actor One</name><role>Lead</role></actor>
  <actor><name>Actor Two</name></actor>
</movie>";

    private const string EPISODE = @"<episodedetails>
  <title>The Pilot</title>
  <season>1</season>
  <episode>2</episode>
  <plot>It begins.</plot>
  <director>John Roe</director>
</episodedetails>";

    private const string SHOW = @"<tvshow>
  <title>Some Show</title>
  <plot>About the show.</plot>
  <genre>Animation</genre>
  <actor><name>Voice One</name></actor>
</tvshow>";

    private readonly TempDirectory media = new TempDirectory();

    public void Dispose()
    {
      media.Dispose();
    }

    private void WriteText(string text, params string[] path)
    {
      var file = media.Combine(path);
      Directory.CreateDirectory(Path.GetDirectoryName(file));
      File.WriteAllText(file, text);
    }

    private FileServer Load(FileInfo cache = null, params string[] views)
    {
      var ids = new Identifiers(ComparerRepository.Lookup("title"), false);
      foreach (var view in views) {
        ids.AddView(view);
      }
      var server = new FileServer(DlnaMediaTypes.All, ids, media.Info);
      if (cache != null) {
        server.SetCacheFile(cache);
      }
      server.Rescanning = false;
      server.Load();
      return server;
    }

    private static IMediaFolder Root(FileServer server)
    {
      return (IMediaFolder)server.GetItem(Identifiers.GENERAL_ROOT);
    }

    private static IMediaResource[] AllItems(IMediaFolder folder)
    {
      return folder.ChildItems
        .Concat(folder.ChildFolders.SelectMany(AllItems))
        .ToArray();
    }

    private static IMetaVideoItem Video(FileServer server)
    {
      return Assert.Single(AllItems(Root(server)).OfType<IMetaVideoItem>());
    }

    private static string TitleOf(IMetaVideoItem video)
    {
      return ((IMediaItem)video).Title;
    }

    [Fact]
    public void MovieInformationComesFromTheNfoFile()
    {
      media.WriteFile("film.mkv");
      WriteText(MOVIE, "film.nfo");
      using (var server = Load()) {
        var video = Video(server);

        Assert.Equal("The Film", TitleOf(video));
        Assert.Equal("Things happen.", video.MetaDescription);
        Assert.Equal("Jane Doe", video.MetaDirector);
        Assert.Equal("Comedy", video.MetaGenre);
        Assert.Equal(new[] {"Actor One", "Actor Two"}, video.MetaActors);
        // The file itself has no length to offer here.
        Assert.Equal(TimeSpan.FromMinutes(95), video.MetaDuration);
      }
    }

    [Theory]
    [InlineData("tvshow.nfo", "Season 1/ep.mkv")]
    [InlineData("tvshow.nfo", "ep.mkv")]
    [InlineData("tvshow.nfo", "Season 1/Extras/ep.mkv")]
    public void EpisodeInformationIsCompletedByTheShow(string show, string episode)
    {
      WriteText(SHOW, show);
      WriteText("x", episode);
      WriteText(EPISODE, Path.ChangeExtension(episode, ".nfo"));
      using (var server = Load()) {
        var video = Video(server);

        Assert.Equal("Some Show S01E02 — The Pilot", TitleOf(video));
        Assert.Equal("It begins.", video.MetaDescription);
        Assert.Equal("John Roe", video.MetaDirector);
        Assert.Equal("Animation", video.MetaGenre);
        Assert.Equal(new[] {"Voice One"}, video.MetaActors);
      }
    }

    /// <summary>
    ///   Without the show's name, the file's name says more than "S01E02".
    /// </summary>
    [Fact]
    public void EpisodeOfAnUnknownShowKeepsTheFileName()
    {
      media.WriteFile("Other Show 1x02.mkv");
      WriteText(EPISODE, "Other Show 1x02.nfo");
      using (var server = Load()) {
        var video = Video(server);

        Assert.Equal("Other Show 1x02 — The Pilot", TitleOf(video));
        Assert.Throws<NotSupportedException>(() => video.MetaGenre);
      }
    }

    [Fact]
    public void SeriesViewUsesTheShowOfTheNfoFile()
    {
      WriteText(SHOW, "tvshow.nfo");
      foreach (var name in new[] {"a", "b"}) {
        media.WriteFile(name + ".mkv");
        WriteText(EPISODE, name + ".nfo");
      }
      using (var server = Load(null, "series")) {
        var folder = Assert.Single(Root(server).ChildFolders);

        Assert.Equal("Some Show", folder.Title);
        Assert.Equal(2, folder.ChildItems.Count());
      }
    }

    [Theory]
    // Scene releases put plain text in their .nfo files.
    [InlineData("== RELEASED BY NOBODY ==")]
    [InlineData("")]
    [InlineData("<movie><title>Broken")]
    [InlineData("<musicvideo><title>Other kind</title></musicvideo>")]
    [InlineData("<movie><title> </title></movie>")]
    [InlineData("<!DOCTYPE movie [<!ENTITY e SYSTEM 'file:///etc/hostname'>]><movie><title>&e;</title></movie>")]
    public void UnusableNfoFilesAreIgnored(string text)
    {
      media.WriteFile("film.mkv");
      WriteText(text, "film.nfo");
      using (var server = Load()) {
        Assert.Equal("film", TitleOf(Video(server)));
      }
    }

    /// <summary>
    ///   Kodi accepts a link after the XML, and files holding several episodes
    ///   have one element for each. Neither is a well-formed document.
    /// </summary>
    [Fact]
    public void OnlyTheFirstElementIsRead()
    {
      media.WriteFile("film.mkv");
      WriteText(MOVIE + "\nhttps://www.imdb.com/title/tt0000001/", "film.nfo");
      using (var server = Load()) {
        Assert.Equal("The Film", TitleOf(Video(server)));
      }
    }

    [Fact]
    public void NumbersThatAreNotNumbersAreIgnored()
    {
      media.WriteFile("film.mkv");
      WriteText("<movie><title>T</title><runtime>long</runtime></movie>", "film.nfo");
      using (var server = Load()) {
        Assert.Null(Video(server).MetaDuration);
      }
    }

    /// <summary>
    ///   The cache is only checked against the video, so what comes from the
    ///   .nfo file must not be stored in it.
    /// </summary>
    [Fact]
    public void ChangedNfoFileIsNoticedDespiteTheCache()
    {
      using (var cache = new TempDirectory()) {
        media.WriteFile("film.mkv");
        WriteText(MOVIE, "film.nfo");
        var file = new FileInfo(cache.Combine("cache.db"));
        using (var server = Load(file)) {
          Assert.Equal("Things happen.", Video(server).MetaDescription);
        }
        WriteText(MOVIE.Replace("Things happen.", "Edited."), "film.nfo");
        using (var server = Load(file)) {
          Assert.Equal("Edited.", Video(server).MetaDescription);
        }
        File.Delete(media.Combine("film.nfo"));
        using (var server = Load(file)) {
          Assert.Null(Video(server).MetaDescription);
          Assert.Equal("film", TitleOf(Video(server)));
        }
      }
    }

    /// <summary>
    ///   A rescan reuses the items of unchanged videos.
    /// </summary>
    [Fact]
    public void ChangedNfoFileIsNoticedByARescan()
    {
      var video = media.WriteFile("film.mkv");
      using (var server = Load()) {
        Assert.Equal("film", TitleOf(Video(server)));
        WriteText(MOVIE, "film.nfo");

        var item = server.GetFile((PlainFolder)Root(server), video);

        Assert.Equal("The Film", item.Title);
      }
    }

    private static readonly Rgb24 red = new Rgb24(200, 30, 30);

    private static readonly Rgb24 blue = new Rgb24(30, 30, 200);

    private void WriteCover(string name, Rgb24 colour)
    {
      using (var image = new Image<Rgb24>(300, 450, colour)) {
        image.SaveAsJpeg(media.Combine(name));
      }
    }

    private static void AssertCover(Rgb24 expected, IMediaCover item)
    {
      Assert.NotNull(item.Cover);
      using (var stream = item.Cover.CreateContentStream())
      using (var image = Image.Load<Rgb24>(stream)) {
        Assert.Equal(216, image.Height);
        var actual = image[image.Width / 2, image.Height / 2];
        Assert.True(
          Math.Abs(expected.R - actual.R) <= 12 && Math.Abs(expected.B - actual.B) <= 12,
          $"expected about {expected}, got {actual}");
      }
    }

    [Fact]
    public void VideoCoverComesFromThePosterThenTheThumb()
    {
      media.WriteFile("film.mkv");
      WriteCover("film-thumb.jpg", blue);
      using (var server = Load()) {
        AssertCover(blue, (IMediaCover)Video(server));

        WriteCover("film-poster.jpg", red);

        AssertCover(red, (IMediaCover)Video(server));
      }
    }

    [Theory]
    [InlineData("folder.jpg")]
    [InlineData("Folder.jpg")]
    public void AudioWithoutArtUsesTheFolderImage(string name)
    {
      media.WriteFile("song.mp3");
      WriteCover(name, red);
      using (var server = Load()) {
        AssertCover(red, Assert.Single(AllItems(Root(server)).OfType<IMediaAudioResource>()));
      }
    }

    [Fact]
    public void EmbeddedArtWinsOverTheFolderImage()
    {
      WriteCover("art.jpg", blue);
      TestMedia.WriteMp3WithArt(media.Combine("song.mp3"), File.ReadAllBytes(media.Combine("art.jpg")));
      WriteCover("folder.jpg", red);
      using (var server = Load()) {
        AssertCover(blue, Assert.Single(AllItems(Root(server)).OfType<IMediaAudioResource>()));
      }
    }

    [Theory]
    [InlineData("$RECYCLE.BIN")]
    [InlineData("$Recycle.Bin")]
    [InlineData("System Volume Information")]
    public void WindowsSystemFoldersAreNotServed(string name)
    {
      WriteText("x", name, "S-1-5-21", "deleted.mkv");
      WriteText("x", "Films", "film.mkv");
      using (var server = Load()) {
        Assert.Equal("Films", Assert.Single(Root(server).ChildFolders).Title);
      }
    }
  }
}
