using System.Text.RegularExpressions;
using ControlR.Libraries.Shared.Helpers;

namespace ControlR.Solution.Tests;

/// <summary>
/// A callout tints its container with the severity color at low alpha, so text and icon drawn in that same
/// color slide together, and light Warning sits at 1.47:1. These assertions
/// hold the text at the WCAG body-text floor and the icon at the non-text floor. They survive branding,
/// which rewrites the severity colors but neither the tint nor the text brush.
/// </summary>
public sealed class CalloutContrastTests
{
  private const double BodyTextContrastFloor = 4.5;
  private const double NonTextContrastFloor = 3.0;

  private static readonly string[] _severities =
  [
    "Primary", "Secondary", "Tertiary", "Info", "Success", "Warning", "Error"
  ];

  private readonly string _stylesPath;
  private readonly string _themePath;

  public CalloutContrastTests()
  {
    var solutionDirResult = IoHelper.GetSolutionDir();
    Assert.True(solutionDirResult.IsSuccess, $"Failed to find solution directory: {solutionDirResult.Reason}");
    _themePath = Path.Combine(
      solutionDirResult.Value,
      "Libraries",
      "ControlR.Libraries.Avalonia",
      "Resources",
      "Theme.axaml");
    _stylesPath = Path.Combine(Path.GetDirectoryName(_themePath)!, "Styles.axaml");
  }

  [Theory]
  [InlineData("Dark")]
  [InlineData("Light")]
  public void CalloutIcon_ClearsTheNonTextContrastFloorOnItsTintedContainer(string theme)
  {
    var section = ReadThemeSection(theme);
    var styles = ReadStyles();
    var surface = ParseColor(ReadColor(section, "SurfaceBrush"), "SurfaceBrush");

    foreach (var severity in _severities)
    {
      var iconKey = ReadIconBrushKey(styles, severity);
      var tintKey = $"{severity}BackgroundBrush";
      var icon = ParseColor(ReadColor(section, iconKey), iconKey);
      var tint = ParseColor(ReadColor(section, tintKey), tintKey);
      var contrast = ContrastRatio((icon.R, icon.G, icon.B), ComposeOver(tint, surface));

      Assert.True(
        contrast >= NonTextContrastFloor,
        $"{theme} {severity} callout icon ({iconKey}) is {contrast:F2}:1 against its tinted container, under the {NonTextContrastFloor}:1 floor.");
    }
  }

  [Theory]
  [InlineData("Dark")]
  [InlineData("Light")]
  public void CalloutMessageText_ClearsTheBodyTextContrastFloorOnItsTintedContainer(string theme)
  {
    var section = ReadThemeSection(theme);
    var styles = ReadStyles();
    var surface = ParseColor(ReadColor(section, "SurfaceBrush"), "SurfaceBrush");

    foreach (var severity in _severities)
    {
      var textKey = ReadMessageTextBrushKey(styles, severity);
      var tintKey = $"{severity}BackgroundBrush";
      var text = ParseColor(ReadColor(section, textKey), textKey);
      var tint = ParseColor(ReadColor(section, tintKey), tintKey);
      var contrast = ContrastRatio((text.R, text.G, text.B), ComposeOver(tint, surface));

      Assert.True(
        contrast >= BodyTextContrastFloor,
        $"{theme} {severity} callout text ({textKey}) is {contrast:F2}:1 against its tinted container, under the {BodyTextContrastFloor}:1 floor.");
    }
  }

  private static (byte R, byte G, byte B) ComposeOver(
    (byte R, byte G, byte B, double A) foreground,
    (byte R, byte G, byte B, double A) background)
  {
    static byte Blend(byte top, byte bottom, double alpha) =>
      (byte)Math.Round(alpha * top + (1 - alpha) * bottom);

    return (
      Blend(foreground.R, background.R, foreground.A),
      Blend(foreground.G, background.G, foreground.A),
      Blend(foreground.B, background.B, foreground.A));
  }

  private static double ContrastRatio(
    (byte R, byte G, byte B) foreground,
    (byte R, byte G, byte B) background)
  {
    var foregroundLuma = RelativeLuminance(foreground);
    var backgroundLuma = RelativeLuminance(background);
    return (Math.Max(foregroundLuma, backgroundLuma) + 0.05) /
      (Math.Min(foregroundLuma, backgroundLuma) + 0.05);
  }

  private static (byte R, byte G, byte B, double A) ParseColor(string hex, string key)
  {
    var digits = hex.TrimStart('#');
    Assert.True(digits.Length is 6 or 8, $"{key} has color '{hex}', which is not #RRGGBB or #AARRGGBB.");

    var offset = digits.Length == 8 ? 2 : 0;
    var alpha = digits.Length == 8 ? Convert.ToByte(digits[..2], 16) / 255d : 1d;
    return (
      Convert.ToByte(digits.Substring(offset, 2), 16),
      Convert.ToByte(digits.Substring(offset + 2, 2), 16),
      Convert.ToByte(digits.Substring(offset + 4, 2), 16),
      alpha);
  }

  private static string ReadColor(string themeSection, string key)
  {
    var match = Regex.Match(themeSection, $"x:Key=\"{key}\" Color=\"([^\"]+)\"");
    Assert.True(match.Success, $"Theme is missing the {key} brush.");
    return match.Groups[1].Value;
  }

  private static string ReadIconBrushKey(string styles, string severity)
  {
    var match = Regex.Match(
      styles,
      $@"PathIcon\.Callout{severity}"">\s*<Setter Property=""Foreground"" Value=""\{{DynamicResource (?<key>[A-Za-z]+)\}}""",
      RegexOptions.Singleline);
    Assert.True(match.Success, $"Styles have no foreground setter for the {severity} callout icon.");
    return match.Groups["key"].Value;
  }

  private static string ReadMessageTextBrushKey(string styles, string severity)
  {
    var match = Regex.Match(
      styles,
      $@"Border\.Callout{severity} TextBlock#MessageText""\s*>\s*<Setter Property=""Foreground"" Value=""\{{DynamicResource (?<key>[A-Za-z]+)\}}""",
      RegexOptions.Singleline);
    Assert.True(match.Success, $"Styles have no foreground setter for the {severity} callout message text.");
    return match.Groups["key"].Value;
  }

  private static double RelativeLuminance((byte R, byte G, byte B) color)
  {
    static double Channel(byte value)
    {
      var scaled = value / 255d;
      return scaled <= 0.03928 ? scaled / 12.92 : Math.Pow((scaled + 0.055) / 1.055, 2.4);
    }

    return 0.2126 * Channel(color.R) +
      0.7152 * Channel(color.G) +
      0.0722 * Channel(color.B);
  }

  private string ReadStyles()
  {
    Assert.True(File.Exists(_stylesPath), $"Styles not found at {_stylesPath}.");
    return File.ReadAllText(_stylesPath);
  }

  private string ReadThemeSection(string theme)
  {
    Assert.True(File.Exists(_themePath), $"Theme not found at {_themePath}.");
    var match = Regex.Match(
      File.ReadAllText(_themePath),
      $"<ResourceDictionary x:Key=\"{theme}\">(.*?)</ResourceDictionary>",
      RegexOptions.Singleline);
    Assert.True(match.Success, $"Theme has no {theme} dictionary.");
    return match.Groups[1].Value;
  }
}
