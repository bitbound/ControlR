let _saveShortcutListener = null;
let _saveShortcutRef = null;

/**
 * Captures Ctrl+S (Cmd+S on Mac) at the document level so the browser's save-page dialog never
 * opens, and routes the shortcut to the page's save handler.
 * @param {object} dotNetRef - DotNetObjectReference to receive OnSaveShortcut
 */
export function registerSaveShortcut(dotNetRef) {
  unregisterSaveShortcut();

  _saveShortcutRef = dotNetRef;
  _saveShortcutListener = (event) => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
      event.preventDefault();
      _saveShortcutRef.invokeMethodAsync('OnSaveShortcut');
    }
  };
  document.addEventListener('keydown', _saveShortcutListener);
}

export function unregisterSaveShortcut() {
  if (_saveShortcutListener !== null) {
    document.removeEventListener('keydown', _saveShortcutListener);
    _saveShortcutListener = null;
  }

  _saveShortcutRef = null;
}