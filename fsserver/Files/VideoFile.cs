using System;
using System.Collections.Generic;
using System.IO;
using NMaier.SimpleDlna.Server;
using NMaier.SimpleDlna.Utilities;
using TagLib;
using File = TagLib.File;

namespace NMaier.SimpleDlna.FileMediaServer
{
  internal sealed class VideoFile
    : BaseFile, IMediaVideoResource, IBookmarkable
  {
    private static readonly TimeSpan emptyDuration = new TimeSpan(0);
    private string[] actors;

    private long? bookmark;

    private string description;

    private string director;

    private TimeSpan? duration;

    private string genre;

    private int? height;

    private bool initialized;

    private NfoInfo nfo;

    private Subtitle subTitle;

    private string title;

    private int? width;

    internal VideoFile(BinaryReader reader, DeserializeInfo di)
      : this(di.Server, di.Info, di.Type)
    {
      actors = reader.ReadStrings();
      description = reader.ReadNullableString();
      director = reader.ReadNullableString();
      genre = reader.ReadNullableString();
      title = reader.ReadNullableString();
      width = reader.ReadNullableInt32();
      height = reader.ReadNullableInt32();
      bookmark = reader.ReadNullableInt64();
      var ts = reader.ReadInt64();
      if (ts > 0) {
        duration = new TimeSpan(ts);
      }
      // The presence of the Subtitle instance is recorded separately from its
      // text, so that "already looked, found none" survives a round trip and
      // does not send us back to ffmpeg on every listing.
      if (reader.ReadBoolean()) {
        subTitle = new Subtitle(reader.ReadNullableString());
      }
      initialized = true;
    }

    internal VideoFile(FileServer server, FileInfo aFile, DlnaMime aType)
      : base(server, aFile, aType, DlnaMediaTypes.Video)
    {
    }

    public long? Bookmark
    {
      get { return bookmark; }
      set {
        bookmark = value;
        Server.UpdateFileCache(this);
      }
    }

    public override IMediaCoverResource Cover =>
      (IMediaCoverResource)FindArtwork() ?? base.Cover;

    public IEnumerable<string> MetaActors
    {
      get {
        MaybeInit();
        return Nfo.Actors ?? actors;
      }
    }

    public string MetaDescription
    {
      get {
        MaybeInit();
        return Nfo.Description ?? description;
      }
    }

    public string MetaDirector
    {
      get {
        MaybeInit();
        return Nfo.Director ?? director;
      }
    }

    public TimeSpan? MetaDuration
    {
      get {
        MaybeInit();
        // The file's own length is exact; the .nfo file's often whole minutes.
        return duration ?? Nfo.Duration;
      }
    }

    public string MetaGenre
    {
      get {
        MaybeInit();
        var rv = Nfo.Genre ?? genre;
        if (string.IsNullOrWhiteSpace(rv)) {
          throw new NotSupportedException();
        }
        return rv;
      }
    }

    public int? MetaHeight
    {
      get {
        MaybeInit();
        return height;
      }
    }

    public int? MetaWidth
    {
      get {
        MaybeInit();
        return width;
      }
    }

    public override IHeaders Properties
    {
      get {
        MaybeInit();
        var rv = base.Properties;
        if (MetaDescription != null) {
          rv.Add("Description", MetaDescription);
        }
        var allActors = Nfo.Actors ?? actors;
        if (allActors != null && allActors.Length != 0) {
          rv.Add("Actors", string.Join(", ", allActors));
        }
        if (MetaDirector != null) {
          rv.Add("Director", MetaDirector);
        }
        var length = MetaDuration;
        if (length != null) {
          rv.Add("Duration", length.Value.FormatDuration());
        }
        var anyGenre = Nfo.Genre ?? genre;
        if (anyGenre != null) {
          rv.Add("Genre", anyGenre);
        }
        if (width != null && height != null) {
          rv.Add(
            "Resolution",
            $"{width.Value}x{height.Value}"
            );
        }
        return rv;
      }
    }

    /// <summary>
    ///   Kept apart from the fields read from the video, which are cached: the
    ///   cache is only checked against the video, so it would go on serving
    ///   what a changed .nfo file used to say.
    /// </summary>
    private NfoInfo Nfo => nfo ?? (nfo = NfoInfo.Read(Item));

    public Subtitle Subtitle
    {
      get {
        try {
          if (subTitle == null) {
            subTitle = new Subtitle(Item);
            Server.UpdateFileCache(this);
          }
        }
        catch (Exception ex) {
          Error("Failed to look up subtitle", ex);
          subTitle = new Subtitle();
        }
        return subTitle;
      }
    }

    public override string Title
    {
      get {
        var info = Nfo;
        if (info.IsMovie && info.Title != null) {
          return info.Title;
        }
        var name = info.EpisodeName ?? base.Title;
        var detail = info.Title ?? title;
        return string.IsNullOrWhiteSpace(detail) ? name : $"{name} — {detail}";
      }
    }

    public override void LoadCover()
    {
      if (FindArtwork() == null) {
        base.LoadCover();
      }
    }

    internal override void ForgetLocalMetadata()
    {
      base.ForgetLocalMetadata();
      nfo = null;
    }

    private Cover FindArtwork()
    {
      var name = System.IO.Path.GetFileNameWithoutExtension(Item.Name);
      return FindArtwork(name + "-poster.jpg", name + "-thumb.jpg");
    }

    internal void Serialize(BinaryWriter writer)
    {
      MaybeInit();
      writer.WriteStrings(actors);
      writer.WriteNullable(description);
      writer.WriteNullable(director);
      writer.WriteNullable(genre);
      writer.WriteNullable(title);
      writer.WriteNullable(width);
      writer.WriteNullable(height);
      writer.WriteNullable(bookmark);
      writer.Write(duration.GetValueOrDefault(emptyDuration).Ticks);
      writer.Write(subTitle != null);
      if (subTitle != null) {
        writer.WriteNullable(subTitle.Text);
      }
    }

    private void MaybeInit()
    {
      if (initialized) {
        return;
      }

      try {
        using (var tl = File.Create(new TagLibFileAbstraction(Item))) {
          try {
            duration = tl.Properties.Duration;
            if (duration.Value.TotalSeconds < 0.1) {
              duration = null;
            }
            width = tl.Properties.VideoWidth;
            height = tl.Properties.VideoHeight;
          }
          catch (Exception ex) {
            Debug("Failed to transpose Properties props", ex);
          }

          try {
            var t = tl.Tag;
            genre = t.FirstGenre;
            title = t.Title;
            description = t.Comment;
            director = t.FirstComposerSort;
            if (string.IsNullOrWhiteSpace(director)) {
              director = t.FirstComposer;
            }
            actors = t.PerformersSort;
            if (actors == null || actors.Length == 0) {
              actors = t.PerformersSort;
              if (actors == null || actors.Length == 0) {
                actors = t.Performers;
                if (actors == null || actors.Length == 0) {
                  actors = t.AlbumArtists;
                }
              }
            }
          }
          catch (Exception ex) {
            Debug("Failed to transpose Tag props", ex);
          }
        }

        initialized = true;

        Server.UpdateFileCache(this);
      }
      catch (CorruptFileException ex) {
        Debug(
          "Failed to read meta data via taglib for file " + Item.FullName, ex);
        initialized = true;
      }
      catch (UnsupportedFormatException ex) {
        Debug(
          "Failed to read meta data via taglib for file " + Item.FullName, ex);
        initialized = true;
      }
      catch (Exception ex) {
        Warn(
          "Unhandled exception reading meta data for file " + Item.FullName,
          ex);
      }
    }
  }
}
