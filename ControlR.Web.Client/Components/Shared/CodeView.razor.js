const DARK_THEME_NAME = 'controlr-dark';
const LIGHT_THEME_NAME = 'controlr-light';

let _currentTheme = DARK_THEME_NAME;
let _themesDefined = false;

/**
 * Initializes a Monaco Editor instance in the given container element.
 * @param {HTMLElement} container - The container element for the editor
 * @param {string} content - Initial content
 * @param {string} language - Language identifier (csharp, powershell, log)
 * @param {boolean} isEditable - Whether the editor should be editable
 * @param {string} themeMode - 'Auto', 'Light', or 'Dark'
 * @param {object|null} changeCallback - DotNetObjectReference to receive OnMonacoContentChanged
 */
export function initMonacoEditor(container, content, language, isEditable, themeMode, changeCallback) {
  if (!container) {
    console.warn('initMonacoEditor called with null container reference.');
    return;
  }

  container._monacoEditor = null;

  require.onLoadError = function (err) {
    console.error('Monaco loader error:', err);
  };

  // editor.main is only a facade over the editor core plus the json/css/html/typescript language
  // services. The tokenizers for languages like powershell and shell live in a separate module
  // that registers each id with a lazy chunk loader; without it, an unknown language silently
  // renders as plain text.
  require(['vs/editor/editor.main', 'vs/basic-languages/monaco.contribution'], function () {
    if (!container) return;

    if (container._monacoEditor) {
      container._monacoEditor.dispose();
      container._monacoEditor = null;
    }

    container.innerHTML = '';

    registerLogLanguage();
    defineControlRThemes();

    _currentTheme = resolveThemeName(themeMode);

    monaco.editor.setTheme(_currentTheme);

    const editor = monaco.editor.create(container, {
      value: container._monacoPendingContent ?? content,
      language: container._monacoPendingLanguage ?? language,
      readOnly: !isEditable,
      minimap: { enabled: true },
      scrollBeyondLastLine: false,
      automaticLayout: true,
      fontSize: 13,
      fontFamily: 'Consolas, "Courier New", monospace',
      wordWrap: 'on',
      lineNumbers: 'on',
      renderLineHighlight: 'none',
      hideCursorInOverviewRuler: true,
      overviewRulerLanes: 0,
      scrollbar: {
        vertical: 'auto',
        horizontal: 'auto',
        useShadows: false,
        verticalScrollbarSize: 10,
        horizontalScrollbarSize: 10
      },
      padding: { top: 8, bottom: 8 },
      lineDecorationsWidth: 0,
      lineNumbersMinChars: 3
    });

    container._monacoEditor = editor;
    container._monacoPendingContent = null;
    container._monacoPendingLanguage = null;

    if (isEditable && changeCallback) {
      // The timer lives on the container so updateMonacoContent and disposeMonacoEditor can cancel
      // a pending change. A closure-scoped timer would survive both and fire late.
      editor.onDidChangeModelContent(() => {
        if (container._monacoSuppressChange) {
          return;
        }
        clearTimeout(container._monacoPendingChange);
        container._monacoPendingChange = setTimeout(() => {
          container._monacoPendingChange = null;
          changeCallback.invokeMethodAsync('OnMonacoContentChanged', editor.getValue());
        }, 200);
      });
    }

    editor.layout();

    // Only read-only viewers open at the tail; an editor must open at the top.
    if (!isEditable && content && content.length > 0) {
      scrollMonacoToBottom(container);
    }
  }, function (err) {
    console.error('Failed to load Monaco editor:', err);
  });
}

/**
 * Updates the Monaco editor in one interop call. Either argument may be null to leave that part
 * alone. Language is applied before the value so the document is tokenized once, in its final
 * language. If the editor is still loading, both are parked for the pending init, because
 * otherwise a quick script switch would be dropped on the floor.
 * @param {HTMLElement} container - The container element for the editor
 * @param {string|null} newContent - New content to set, or null to keep it
 * @param {string|null} newLanguage - Monaco language identifier, or null to keep it
 */
export function updateMonacoContent(container, newContent, newLanguage) {
  if (!container) {
    return;
  }

  if (!container._monacoEditor) {
    if (newContent !== null) {
      container._monacoPendingContent = newContent;
    }
    if (newLanguage) {
      container._monacoPendingLanguage = newLanguage;
    }
    return;
  }

  // A pending debounce reads getValue() at fire time. Drop it so this programmatic update is not
  // echoed back as a user edit, which would flag the freshly loaded script as unsaved.
  clearTimeout(container._monacoPendingChange);
  container._monacoPendingChange = null;

  const model = container._monacoEditor.getModel();
  if (!model) {
    return;
  }

  if (newLanguage) {
    monaco.editor.setModelLanguage(model, newLanguage);
  }

  if (newContent !== null) {
    // Per-container so one editor's programmatic update cannot swallow another editor's changes,
    // and try/finally so a throw from setValue cannot leave the flag stuck on.
    container._monacoSuppressChange = true;
    try {
      model.setValue(newContent);
    } finally {
      container._monacoSuppressChange = false;
    }
  }
}

/**
 * Applies a theme to the Monaco editor.
 * @param {string} themeMode - 'Auto', 'Light', or 'Dark'
 */
export function updateMonacoTheme(themeMode) {
  if (typeof monaco === 'undefined') return;

  defineControlRThemes();
  _currentTheme = resolveThemeName(themeMode);
  monaco.editor.setTheme(_currentTheme);
}

/**
 * Scrolls the Monaco editor to the bottom of its content.
 * @param {HTMLElement} container - The container element for the editor
 */
export function scrollMonacoToBottom(container) {
  if (!container || !container._monacoEditor) {
    return;
  }

  const editor = container._monacoEditor;
  const model = editor.getModel();
  if (!model) return;

  const maxLine = model.getLineCount();
  if (maxLine > 0) {
    editor.setScrollTop(editor.getScrollHeight() - container.clientHeight);
  }
}

/**
 * Disposes a Monaco Editor instance to free resources.
 * @param {HTMLElement} container - The container element for the editor
 */
export function disposeMonacoEditor(container) {
  if (!container || !container._monacoEditor) {
    return;
  }

  // Cancel any pending change so it cannot invoke the component after disposal. The .NET side owns
  // the DotNetObjectReference and disposes it; here we only drop the timer.
  clearTimeout(container._monacoPendingChange);
  container._monacoPendingChange = null;

  container._monacoEditor.dispose();
  container._monacoEditor = null;
}

function registerLogLanguage() {
  if (typeof monaco === 'undefined') return;
  if (!monaco.languages.getLanguages().some(l => l.id === 'log')) {
    monaco.languages.register({ id: 'log' });
  }

  monaco.languages.setMonarchTokensProvider('log', {
    ignoreCase: true,
    tokenizer: {
      root: [
        [/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}(?: [+-]\d{2}:\d{2})?/, 'log.date'],
        [/\[(?:trace|trc|debug|dbg|info|inf|notice|ntc)\]/, 'log.info'],
        [/\[(?:warn|wrn|warning)\]/, 'log.warning'],
        [/\[(?:err|error|fatal|fail|critical|crt)\]/, 'log.error'],
        [/^\s*--- End of inner exception stack trace ---$/, 'log.stack'],
        [/^\s*--->.*$/, 'log.stack'],
        [/^\s+at\s+.*$/, 'log.stack'],
        [/\b(?:[A-Za-z_][\w`+]*\.)+[A-Za-z_][\w`+]*(?:Exception|Error)\b(?::)?/, 'log.exception'],
        [/\{/, { token: 'delimiter.bracket', next: '@metadata' }],
        [/\b[A-Za-z][A-Za-z0-9_.-]*(?=:\s)/, 'log.meta.key'],
        [/"(?:[^"\\]|\\.)*"/, 'string'],
        [/[A-Za-z][A-Za-z0-9_.-]*:/, 'log.meta.key'],
        [/[-A-Za-z0-9_/.]+:\d+/, 'log.stack'],
        [/\b0x[0-9a-f]+\b/, 'number.hex'],
        [/\b\d+\b/, 'number']
      ],
      metadata: [
        [/\}/, { token: 'delimiter.bracket', next: '@pop' }],
        [/\b[A-Za-z][A-Za-z0-9_.-]*(?=:\s)/, 'log.meta.key'],
        [/"(?:[^"\\]|\\.)*"/, 'string'],
        [/\b(?:true|false|null)\b/, 'keyword'],
        [/\b\d+\b/, 'number'],
        [/,/, 'delimiter'],
        [/\s+/, 'white']
      ]
    }
  });
}

function defineControlRThemes() {
  if (typeof monaco === 'undefined') return;
  if (_themesDefined) return;
  _themesDefined = true;

  monaco.editor.defineTheme(DARK_THEME_NAME, {
    base: 'vs-dark',
    inherit: true,
    rules: [
      { token: 'log.info', foreground: '#4FC1FF' },
      { token: 'log.warning', foreground: '#DCDCAA' },
      { token: 'log.error', foreground: '#F44747' },
      { token: 'log.date', foreground: '#B5CEA8' },
      { token: 'log.exception', foreground: '#F48771' },
      { token: 'log.stack', foreground: '#F48771' },
      { token: 'log.meta', foreground: '#CCCCCC' },
      { token: 'log.meta.key', foreground: '#C586C0' }
    ],
    colors: {
      'editor.background': '#121212',
      'editor.foreground': '#dedede',
      'editorLineNumber.foreground': '#636363',
      'editorLineNumber.activeForeground': '#dedede',
      'editorCursor.foreground': '#dedede',
      'editor.selectionBackground': '#2a2a2a',
      'editor.inactiveSelectionBackground': '#1a1a1a',
      'editorWhitespace.foreground': '#2a2a2a',
      'editor.lineHighlightBackground': '#141414',
      'editorOverviewRuler.border': '#1a1a1a',
      'scrollbarSlider.background': '#2a2a2a',
      'scrollbarSlider.hoverBackground': '#3c3c3c',
      'scrollbarSlider.activeBackground': '#4f4f4f'
    }
  });

  monaco.editor.defineTheme(LIGHT_THEME_NAME, {
    base: 'vs',
    inherit: true,
    rules: [
      { token: 'log.info', foreground: '#007ACC' },
      { token: 'log.warning', foreground: '#795E26' },
      { token: 'log.error', foreground: '#CD3131' },
      { token: 'log.date', foreground: '#098658' },
      { token: 'log.exception', foreground: '#C72E0F' },
      { token: 'log.stack', foreground: '#C72E0F' },
      { token: 'log.meta', foreground: '#666666' },
      { token: 'log.meta.key', foreground: '#AF00DB' }
    ],
    colors: {
      'editor.background': '#FAFAFA',
      'editor.foreground': '#212121',
      'editorLineNumber.foreground': '#999999',
      'editorLineNumber.activeForeground': '#212121',
      'editorCursor.foreground': '#212121',
      'editor.selectionBackground': '#dcdcdc',
      'editor.inactiveSelectionBackground': '#e8e8e8',
      'editorWhitespace.foreground': '#dcdcdc',
      'editor.lineHighlightBackground': '#f5f5f5',
      'editorOverviewRuler.border': '#e8e8e8',
      'scrollbarSlider.background': '#dcdcdc',
      'scrollbarSlider.hoverBackground': '#cccccc',
      'scrollbarSlider.activeBackground': '#b3b3b3'
    }
  });
}

function resolveThemeName(themeMode) {
  if (themeMode === 'Light') {
    return LIGHT_THEME_NAME;
  }
  if (themeMode === 'Dark') {
    return DARK_THEME_NAME;
  }
  return detectThemeMode();
}

function detectThemeMode() {
  if (typeof window === 'undefined') return DARK_THEME_NAME;
  return window.matchMedia('(prefers-color-scheme: dark)').matches ? DARK_THEME_NAME : LIGHT_THEME_NAME;
}
