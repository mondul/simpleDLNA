using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using log4net;

namespace NMaier.SimpleDlna.FileMediaServer
{
  /// <summary>
  ///   What the .nfo files that media managers such as Kodi write say about a
  ///   video: "film.nfo" beside "film.mkv" and, for an episode, the show's
  ///   "tvshow.nfo" in its folder or up to two folders above.
  /// </summary>
  internal sealed class NfoInfo
  {
    private const long MAX_CHARACTERS = 4 * 1024 * 1024;

    private static readonly NfoInfo none = new NfoInfo();

    private static readonly ILog logger = LogManager.GetLogger(typeof (NfoInfo));

    private NfoInfo()
    {
    }

    public string[] Actors { get; private set; }

    public string Description { get; private set; }

    public string Director { get; private set; }

    public TimeSpan? Duration { get; private set; }

    /// <summary>
    ///   Show and number, such as "Some Show S01E02", when all are known.
    /// </summary>
    public string EpisodeName { get; private set; }

    public string Genre { get; private set; }

    public bool IsMovie { get; private set; }

    public string Title { get; private set; }

    /// <summary>
    ///   Never null; without a usable file, all properties are.
    /// </summary>
    public static NfoInfo Read(FileInfo video)
    {
      var root = Load(Path.ChangeExtension(video.FullName, ".nfo"));
      switch (root?.Name.LocalName) {
      case "movie":
        return new NfoInfo(root, null) {IsMovie = true};
      case "episodedetails":
        return new NfoInfo(root, FindShow(video.Directory));
      default:
        return none;
      }
    }

    private NfoInfo(XElement item, XElement show)
    {
      Title = Text(item, "title");
      Description = Text(item, "plot");
      Director = Text(item, "director");
      Genre = Text(item, "genre") ?? Text(show, "genre");
      Actors = ReadActors(item) ?? ReadActors(show);
      Duration = ReadDuration(item);

      var showTitle = Text(show, "title") ?? Text(item, "showtitle");
      var season = Number(Text(item, "season"));
      var episode = Number(Text(item, "episode"));
      if (showTitle != null && season.HasValue && episode.HasValue) {
        // The "series" view recognises this form.
        EpisodeName = string.Format(
          CultureInfo.InvariantCulture, "{0} S{1:D2}E{2:D2}", showTitle, season, episode);
      }
    }

    private static XElement FindShow(DirectoryInfo folder)
    {
      for (var i = 0; i < 3 && folder != null; i++, folder = folder.Parent) {
        var root = Load(Path.Combine(folder.FullName, "tvshow.nfo"));
        if (root?.Name.LocalName == "tvshow") {
          return root;
        }
      }
      return null;
    }

    private static XElement Load(string path)
    {
      if (!File.Exists(path)) {
        return null;
      }
      // A fragment, because a link or further episodes may follow the first
      // element. Fragments can't declare entities, so a file from the internet
      // can't make the server read other files either.
      var settings = new XmlReaderSettings
      {
        ConformanceLevel = ConformanceLevel.Fragment,
        DtdProcessing = DtdProcessing.Prohibit,
        MaxCharactersInDocument = MAX_CHARACTERS,
        XmlResolver = null
      };
      try {
        using (var stream = File.OpenRead(path))
        using (var reader = XmlReader.Create(stream, settings)) {
          while (reader.Read()) {
            if (reader.NodeType == XmlNodeType.Element) {
              return (XElement)XNode.ReadFrom(reader);
            }
          }
        }
      }
      catch (Exception ex) when (ex is XmlException || ex is IOException ||
                                 ex is UnauthorizedAccessException) {
        // Not worth a warning: scene releases put plain text in .nfo files.
        logger.Debug("Failed to read " + path, ex);
      }
      return null;
    }

    private static int? Number(string text)
    {
      int rv;
      return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out rv)
        ? rv
        : (int?)null;
    }

    private static string[] ReadActors(XElement parent)
    {
      var rv = parent?.Elements("actor")
        .Select(a => Text(a, "name"))
        .Where(n => n != null)
        .ToArray();
      return rv == null || rv.Length == 0 ? null : rv;
    }

    private static TimeSpan? ReadDuration(XElement item)
    {
      var seconds = Number(Text(
        item.Element("fileinfo")?.Element("streamdetails")?.Element("video"), "durationinseconds"));
      if (seconds > 0) {
        return TimeSpan.FromSeconds(seconds.Value);
      }
      var minutes = Number(Text(item, "runtime"));
      return minutes > 0 ? TimeSpan.FromMinutes(minutes.Value) : (TimeSpan?)null;
    }

    private static string Text(XElement parent, string name)
    {
      return parent?.Elements(name)
        .Select(e => e.Value.Trim())
        .FirstOrDefault(v => v.Length != 0);
    }
  }
}
