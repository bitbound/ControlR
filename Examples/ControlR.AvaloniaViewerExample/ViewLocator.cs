using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ControlR.AvaloniaViewerExample.ViewModels;

namespace ControlR.AvaloniaViewerExample;

  /// <summary>
  /// Given a view model, returns the corresponding view if possible.
  /// </summary>
  [RequiresUnreferencedCode(
      "Default implementation of ViewLocator involves reflection which may be trimmed away.",
      Url = "https://docs.avaloniaui.net/docs/concepts/view-locator")]
  public class ViewLocator : IDataTemplate
  {
      public Control? Build(object? param)
      {
          if (param is null)
              return null;

          var fullName = param.GetType().FullName
            ?? throw new InvalidOperationException($"{param.GetType().Name} has no full type name.");
          var name = fullName.Replace("ViewModel", "View", StringComparison.Ordinal);
          var type = Type.GetType(name);

          if (type != null)
          {
              var instance = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException($"Could not create an instance of {type}.");
              return (Control)instance;
          }

          return new TextBlock { Text = "Not Found: " + name };
      }

      public bool Match(object? data)
      {
          return data is ViewModelBase;
      }
  }
