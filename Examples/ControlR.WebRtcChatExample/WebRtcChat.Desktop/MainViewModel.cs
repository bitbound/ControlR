using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlR.WebRtc.PeerConnection;
using System.Collections.ObjectModel;
using System.Text.Json;

namespace ControlR.WebRtcChatExample.Desktop;

public partial class MainViewModel : ObservableObject
{
  private ChatClient? _client;

  public MainViewModel()
  {
    LoadSettings();
  }

  [ObservableProperty]
  public partial string ConnectLabel { get; set; } = "Connect";
  public ObservableCollection<string> DebugLog { get; } = [];

  [ObservableProperty]
  public partial string DisplayName { get; set; } = "desktop";

  [ObservableProperty]
  public partial string InputText { get; set; } = string.Empty;
  public ObservableCollection<PeerRow> Peers { get; } = [];

  [ObservableProperty]
  public partial string Room { get; set; } = "demo";

  [ObservableProperty]
  public partial string ServerUrl { get; set; } = "ws://localhost:5199/ws";

  [ObservableProperty]
  public partial string Status { get; set; } = "Not connected.";

  [ObservableProperty]
  public partial string StunUrl { get; set; } = "stun:stun.l.google.com:19302";
  public ObservableCollection<string> Transcript { get; } = [];

  [ObservableProperty]
  public partial string TurnCredential { get; set; } = string.Empty;

  [ObservableProperty]
  public partial string TurnUrl { get; set; } = string.Empty;

  [ObservableProperty]
  public partial string TurnUsername { get; set; } = string.Empty;

  [ObservableProperty]
  public partial bool UseLoopbackCandidates { get; set; }

  [ObservableProperty]
  public partial bool UseTurn { get; set; } = true;

  // The TURN credential rides in this file, so it lives under the user's local app data, not the repo.
  private static string SettingsPath =>
    Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
      "ControlR.WebRtcChatExample",
      "settings.json");

  private RTCConfiguration BuildConfiguration()
  {
    List<RTCIceServer> iceServers = [];

    if (!string.IsNullOrWhiteSpace(StunUrl))
    {
      iceServers.Add(new RTCIceServer([StunUrl.Trim()]));
    }

    if (UseTurn && !string.IsNullOrWhiteSpace(TurnUrl))
    {
      iceServers.Add(
        new RTCIceServer(
          [TurnUrl.Trim()],
          string.IsNullOrWhiteSpace(TurnUsername) ? null : TurnUsername.Trim(),
          string.IsNullOrWhiteSpace(TurnCredential) ? null : TurnCredential));
    }

    return new RTCConfiguration
    {
      IceServers = iceServers,
      IncludeLoopbackCandidates = UseLoopbackCandidates
    };
  }

  [RelayCommand]
  private async Task Connect()
  {
    SaveSettings();

    if (_client is not null)
    {
      await Disconnect();
      return;
    }

    if (!Uri.TryCreate(ServerUrl, UriKind.Absolute, out var uri))
    {
      Status = "Server URL is not a valid absolute URI.";
      return;
    }

    var client = new ChatClient(uri, Room, DisplayName, BuildConfiguration());
    client.ActivityLogged += message =>
    {
      if (ReferenceEquals(_client, client))
      {
        Dispatcher.UIThread.Post(() => Status = message);
      }
    };
    client.ChatMessageReceived += (from, text) =>
    {
      if (ReferenceEquals(_client, client))
      {
        Dispatcher.UIThread.Post(() => Transcript.Add($"{from}: {text}"));
      }
    };
    client.DebugLogged += message =>
    {
      if (ReferenceEquals(_client, client))
      {
        Dispatcher.UIThread.Post(() =>
        {
          DebugLog.Add(message);

          // A long-lived session gathers candidates every connection; keep the panel bounded.
          while (DebugLog.Count > 2000)
          {
            DebugLog.RemoveAt(0);
          }
        });
      }
    };
    client.PeersChanged += () =>
    {
      if (ReferenceEquals(_client, client))
      {
        Dispatcher.UIThread.Post(RefreshPeers);
      }
    };
    _client = client;

    try
    {
      await client.Connect();
      ConnectLabel = "Disconnect";
      Status = "Connected. Waiting for the room roster.";
    }
    catch (Exception ex)
    {
      await client.DisposeAsync();
      _client = null;
      Status = $"Could not connect: {ex.Message}";
    }
  }

  private async Task Disconnect()
  {
    if (_client is null)
    {
      return;
    }

    await _client.DisposeAsync();
    _client = null;
    ConnectLabel = "Connect";
    Status = "Not connected.";
    Peers.Clear();
    DebugLog.Clear();
  }

  private void LoadSettings()
  {
    try
    {
      if (File.Exists(SettingsPath)
          && JsonSerializer.Deserialize<ChatSettings>(File.ReadAllText(SettingsPath)) is { } saved)
      {
        ServerUrl = saved.ServerUrl;
        Room = saved.Room;
        DisplayName = saved.DisplayName;
        StunUrl = saved.StunUrl;
        TurnUrl = saved.TurnUrl;
        TurnUsername = saved.TurnUsername;
        TurnCredential = saved.TurnCredential;
        UseTurn = saved.UseTurn;
        UseLoopbackCandidates = saved.UseLoopbackCandidates;
      }
    }
    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
    {
      // Unreadable settings only mean the first-run defaults stay.
    }
  }

  private void RefreshPeers()
  {
    Peers.Clear();

    foreach (var peer in _client?.Peers ?? [])
    {
      Peers.Add(new PeerRow(peer.Name, peer.IsOpen));
    }
  }

  private void SaveSettings()
  {
    try
    {
      Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
      File.WriteAllText(
        SettingsPath,
        JsonSerializer.Serialize(
          new ChatSettings(
            ServerUrl,
            Room,
            DisplayName,
            StunUrl,
            TurnUrl,
            TurnUsername,
            TurnCredential,
            UseTurn,
            UseLoopbackCandidates)));
    }
    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
    {
      // A settings file that will not write never blocks a connect attempt.
    }
  }

  [RelayCommand]
  private void Send()
  {
    if (_client is null || string.IsNullOrWhiteSpace(InputText))
    {
      return;
    }

    _client.Send(InputText);
    Transcript.Add($"{DisplayName} (me): {InputText}");
    InputText = string.Empty;
  }

  public sealed record PeerRow(string Name, bool IsOpen)
  {
    public IBrush Background { get; } = IsOpen ? Brushes.SeaGreen : Brushes.Gray;
    public string Display { get; } = $"{Name} ({(IsOpen ? "open" : "connecting")})";
  }

  private sealed record ChatSettings(
    string ServerUrl,
    string Room,
    string DisplayName,
    string StunUrl,
    string TurnUrl,
    string TurnUsername,
    string TurnCredential,
    bool UseTurn,
    bool UseLoopbackCandidates);
}
