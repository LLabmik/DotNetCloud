// Text editor interop (window.dotnetcloudTextEditor).
//
// The component (DotNetCloud.UI.Shared/Components/Editors/TextEditor.razor) owns the editing
// rules; this file only reads the textarea's text + selection, writes results back, wires the
// keyboard shortcuts and keeps the line-number gutter scrolled with the text.
window.dotnetcloudTextEditor = (function () {
  "use strict";

  // Selection snapshot taken when the textarea loses focus. Clicking a toolbar button blurs the
  // textarea, and some browsers drop the live selection at that point — without the snapshot a
  // highlighted block would look unselected and indent/outdent would act on the wrong lines.
  var SAVED_SELECTION = "__dncTextEditorSelection";
  var EDITOR_TEXTAREA_CLASS = "text-editor-textarea";
  var READONLY_CLASS = "is-readonly";
  var KEY_HANDLER = "__dncTextEditorKeyHandler";
  var SCROLL_HANDLER = "__dncTextEditorScrollHandler";
  var DOTNET_REF = "__dncTextEditorDotNetRef";

  function isEditorTextarea(element) {
    return (
      !!element &&
      element.tagName === "TEXTAREA" &&
      typeof element.classList !== "undefined" &&
      element.classList.contains(EDITOR_TEXTAREA_CLASS)
    );
  }

  // Capture phase: blur does not bubble, so listen on the document with capture enabled.
  document.addEventListener(
    "blur",
    function (event) {
      var element = event.target;
      if (!isEditorTextarea(element)) {
        return;
      }

      element[SAVED_SELECTION] = {
        start: element.selectionStart,
        end: element.selectionEnd,
      };
    },
    true,
  );

  // Once the user is back in the textarea (or typing), the live selection is authoritative.
  document.addEventListener(
    "focusin",
    function (event) {
      if (isEditorTextarea(event.target)) {
        event.target[SAVED_SELECTION] = null;
      }
    },
    true,
  );

  document.addEventListener(
    "input",
    function (event) {
      if (isEditorTextarea(event.target)) {
        event.target[SAVED_SELECTION] = null;
      }
    },
    true,
  );

  function setSelection(textareaElement, start, end) {
    if (!textareaElement || !document.contains(textareaElement)) {
      return;
    }

    try {
      textareaElement.focus();
      textareaElement.setSelectionRange(start, end);
    } catch (error) {
      // Detached or unfocusable element — the text was still updated, so ignore.
    }
  }

  function scrollRangeIntoView(textareaElement, start) {
    try {
      var computed = window.getComputedStyle(textareaElement);
      var lineHeight = parseFloat(computed.lineHeight);
      if (!lineHeight || isNaN(lineHeight)) {
        return;
      }

      var paddingTop = parseFloat(computed.paddingTop) || 0;
      var text = textareaElement.value || "";
      var end = Math.max(0, Math.min(start, text.length));

      var line = 0;
      for (var i = 0; i < end; i++) {
        if (text.charCodeAt(i) === 10) {
          line++;
        }
      }

      var lineTop = line * lineHeight;
      var lineBottom = lineTop + lineHeight;

      if (lineTop < textareaElement.scrollTop) {
        textareaElement.scrollTop = Math.max(0, lineTop - paddingTop);
      } else if (lineBottom > textareaElement.scrollTop + textareaElement.clientHeight) {
        textareaElement.scrollTop = lineBottom - textareaElement.clientHeight + paddingTop;
      }
    } catch (error) {
      // Scroll positioning is best effort; the selection itself still moved.
    }
  }

  function syncGutter(textareaElement, gutterElement) {
    if (textareaElement && gutterElement) {
      gutterElement.scrollTop = textareaElement.scrollTop;
    }
  }

  function invoke(textareaElement, method, args) {
    var reference = textareaElement[DOTNET_REF];
    if (reference && typeof reference.invokeMethodAsync === "function") {
      reference.invokeMethodAsync(method, args).catch(function () {});
    }
  }

  return {
    /**
     * Current text and selection of the editor textarea.
     * Uses the selection remembered on blur when the live one has collapsed, so a
     * highlighted block survives a toolbar button's focus change.
     * Returns null when the element is gone (stale Blazor element reference).
     */
    readState: function (textareaElement) {
      if (!isEditorTextarea(textareaElement)) {
        return null;
      }

      var value =
        typeof textareaElement.value === "string" ? textareaElement.value : "";
      var start = textareaElement.selectionStart;
      var end = textareaElement.selectionEnd;

      if (typeof start !== "number" || typeof end !== "number") {
        start = value.length;
        end = value.length;
      }

      var saved = textareaElement[SAVED_SELECTION];
      if (
        start === end &&
        saved &&
        saved.end > saved.start &&
        saved.end <= value.length
      ) {
        start = saved.start;
        end = saved.end;
      }

      return { value: value, selectionStart: start, selectionEnd: end };
    },

    /**
     * Writes edited text back into the textarea and restores the selection.
     * Blazor re-renders the bound `value` right after this returns (which collapses the caret
     * to the end of the text), so the selection is applied twice: now, and once the render
     * batch has been flushed.
     */
    writeState: function (textareaElement, value, selectionStart, selectionEnd) {
      if (!isEditorTextarea(textareaElement)) {
        return;
      }

      textareaElement.value =
        value === undefined || value === null ? "" : value;
      textareaElement[SAVED_SELECTION] = null;

      setSelection(textareaElement, selectionStart, selectionEnd);
      scrollRangeIntoView(textareaElement, selectionStart);
      setTimeout(function () {
        setSelection(textareaElement, selectionStart, selectionEnd);
      }, 0);
    },

    /**
     * Selects a range and scrolls it into view (used to reveal a find match).
     * Does NOT focus the textarea, so typing in the find box keeps its focus.
     */
    selectRange: function (textareaElement, start, end) {
      if (!isEditorTextarea(textareaElement)) {
        return;
      }

      try {
        textareaElement.setSelectionRange(start, end);
      } catch (error) {
        // Detached element — nothing to select.
      }

      scrollRangeIntoView(textareaElement, start);
    },

    /**
     * Wires keyboard shortcuts (Tab/Shift+Tab indent, Ctrl+Z/Y undo/redo, Ctrl+F find,
     * Ctrl+S save) and keeps the line-number gutter scrolled with the textarea.
     */
    attach: function (textareaElement, gutterElement, dotNetRef) {
      if (!isEditorTextarea(textareaElement) || !dotNetRef) {
        return;
      }

      textareaElement[DOTNET_REF] = dotNetRef;

      if (!textareaElement[KEY_HANDLER]) {
        var keyHandler = function (event) {
          if (event.isComposing) {
            return;
          }

          var modifier = event.ctrlKey || event.metaKey;

          if (event.key === "Tab" && !modifier && !event.altKey) {
            // A read-only editor is not a keyboard trap: Tab keeps its normal meaning so
            // keyboard focus can always leave the textarea.
            if (textareaElement.classList.contains(READONLY_CLASS)) {
              return;
            }

            event.preventDefault();
            invoke(textareaElement, "OnTabKeyAsync", !!event.shiftKey);
            return;
          }

          if (modifier && !event.altKey) {
            var key = (event.key || "").toLowerCase();
            if (key === "z") {
              event.preventDefault();
              invoke(
                textareaElement,
                event.shiftKey ? "OnRedoKeyAsync" : "OnUndoKeyAsync",
              );
            } else if (key === "y") {
              event.preventDefault();
              invoke(textareaElement, "OnRedoKeyAsync");
            } else if (key === "f") {
              event.preventDefault();
              invoke(textareaElement, "OnFindKeyAsync");
            } else if (key === "s") {
              event.preventDefault();
              invoke(textareaElement, "OnSaveKeyAsync");
            }
          }
        };

        textareaElement[KEY_HANDLER] = keyHandler;
        textareaElement.addEventListener("keydown", keyHandler);
      }

      if (gutterElement && !textareaElement[SCROLL_HANDLER]) {
        var scrollHandler = function () {
          syncGutter(textareaElement, gutterElement);
        };

        textareaElement[SCROLL_HANDLER] = scrollHandler;
        textareaElement.addEventListener("scroll", scrollHandler);
      }
    },

    /**
     * Removes the keyboard and scroll handlers again (component disposal).
     */
    detach: function (textareaElement) {
      if (!textareaElement) {
        return;
      }

      if (textareaElement[KEY_HANDLER]) {
        textareaElement.removeEventListener("keydown", textareaElement[KEY_HANDLER]);
        textareaElement[KEY_HANDLER] = null;
      }

      if (textareaElement[SCROLL_HANDLER]) {
        textareaElement.removeEventListener("scroll", textareaElement[SCROLL_HANDLER]);
        textareaElement[SCROLL_HANDLER] = null;
      }

      textareaElement[DOTNET_REF] = null;
    },

    /**
     * Fetches a file's text content inline with the browser's credentials.
     */
    fetchText: async function (url) {
      var response = await fetch(url, { credentials: "include" });
      if (!response.ok) {
        throw new Error("Failed to fetch: " + response.status);
      }
      return await response.text();
    },

    /**
     * Saves text content back to the server with the browser's credentials.
     * Returns true on success, false when the server rejected the save.
     */
    saveText: async function (url, text) {
      var response = await fetch(url, {
        method: "PUT",
        credentials: "include",
        headers: { "Content-Type": "text/plain; charset=utf-8" },
        body: text === undefined || text === null ? "" : text,
      });
      return response.ok;
    },
  };
})();
