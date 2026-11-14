using Microsoft.JSInterop;

namespace ControlR.Web.Client.Components.Shared;

public partial class CodeView : JsInteropableComponent
{
  private DotNetObjectReference<CodeView>? _componentRef;
  private ElementReference _containerElementRef;
  private string? _lastCodeContent;
  private string? _lastLanguage;

  [Parameter]
  public string? CodeContent { get; set; }
  [Parameter]
  public EventCallback<string?> CodeContentChanged { get; set; }
  [Parameter]
  public bool IsEditable { get; set; }
  [Parameter]
  public CodeViewLanguage Language { get; set; }
  [Inject]
  public required IMessenger Messenger { get; init; }
  [Parameter]
  public bool ScrollToBottomOnLoad { get; set; }
  [Inject]
  public required IThemeStateProvider ThemeState { get; init; }

  private string LanguageString => MonacoLanguageFor(Language);

  /// <summary>
  /// The Monaco language id for a view language. The ids must match those registered by the
  /// basic-languages module the editor loads; an unregistered id renders silently as plain text.
  /// </summary>
  public static string MonacoLanguageFor(CodeViewLanguage language) =>
    language switch
    {
      CodeViewLanguage.CSharp => "csharp",
      CodeViewLanguage.PowerShell => "powershell",
      CodeViewLanguage.Bash => "shell",
      CodeViewLanguage.Log => "log",
      _ => "plaintext"
    };

  /// <summary>
  /// Called from the editor's model-change listener. The bound content is recorded first so the
  /// round trip back through the parent does not re-push it into Monaco and move the caret.
  /// </summary>
  [JSInvokable]
  public async Task OnMonacoContentChanged(string content)
  {
    _lastCodeContent = content;
    await CodeContentChanged.InvokeAsync(content);
  }

  protected override async ValueTask DisposeAsync(bool disposing)
  {
    if (disposing)
    {
      Messenger.UnregisterAll(this);

      if (IsJsModuleReady)
      {
        await JsModule.InvokeVoidAsync("disposeMonacoEditor", _containerElementRef);
      }

      _componentRef?.Dispose();
    }
    await base.DisposeAsync(disposing);
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    await base.OnAfterRenderAsync(firstRender);

    if (!RendererInfo.IsInteractive)
    {
      return;
    }

    if (firstRender)
    {
      await WaitForJsModule();

      if (IsEditable && CodeContentChanged.HasDelegate)
      {
        _componentRef = DotNetObjectReference.Create(this);
      }

      await JsModule.InvokeVoidAsync(
        "initMonacoEditor",
        _containerElementRef,
        CodeContent ?? string.Empty,
        LanguageString,
        IsEditable,
        ThemeState.CurrentThemeMode,
        _componentRef);


      if (ScrollToBottomOnLoad && !string.IsNullOrEmpty(CodeContent))
      {
        await JsModule.InvokeVoidAsync("scrollMonacoToBottom", _containerElementRef);
      }

      _lastCodeContent = CodeContent;
      _lastLanguage = LanguageString;
      return;
    }

    var languageChanged = LanguageString != _lastLanguage;

    if (CodeContent != _lastCodeContent || languageChanged)
    {
      await WaitForJsModule();
      await JsModule.InvokeVoidAsync(
        "updateMonacoContent",
        _containerElementRef,
        CodeContent != _lastCodeContent ? CodeContent ?? string.Empty : null,
        languageChanged ? LanguageString : null);
      _lastCodeContent = CodeContent;
      _lastLanguage = LanguageString;
    }
  }

  protected override void OnInitialized()
  {
    base.OnInitialized();
    Messenger.Register<ThemeChangedMessage>(this, HandleThemeChanged);
  }

  private async Task HandleThemeChanged(object subscriber, ThemeChangedMessage message)
  {
    if (!RendererInfo.IsInteractive || !IsJsModuleReady)
    {
      return;
    }

    await JsModule.InvokeVoidAsync("updateMonacoTheme", message.ThemeMode);
  }
}

public enum CodeViewLanguage
{
  None,
  CSharp,
  PowerShell,
  Bash,
  Log
}

/// <summary>
/// Chooses the editor language from the script name's extension. A ".sh" or ".bash" name highlights
/// as shell; everything else stays PowerShell, which is what the library has always held. This
/// drives colorization only; script execution still runs PowerShell regardless of name.
/// </summary>
public static class ScriptEditorLanguage
{
  public static CodeViewLanguage ForScriptName(string scriptName) =>
    scriptName.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) ||
    scriptName.EndsWith(".bash", StringComparison.OrdinalIgnoreCase)
      ? CodeViewLanguage.Bash
      : CodeViewLanguage.PowerShell;
}
