// Markdown editor interop (window.dotnetcloudMarkdownEditor).
//
// The component (DotNetCloud.UI.Shared/Components/Editors/MarkdownEditor.razor) owns the
// formatting rules; this file only reads the textarea's text + selection and writes the
// formatted result back, so the text edits themselves stay unit-testable in C#.
window.dotnetcloudMarkdownEditor = (function () {
  "use strict";

  // Selection snapshot taken when the textarea loses focus. Clicking a toolbar button blurs the
  // textarea, and some browsers drop the live selection at that point — without the snapshot a
  // highlighted block would look unselected and the toolbar would insert its placeholder instead
  // of formatting the text the user highlighted.
  var SAVED_SELECTION = "__dncMarkdownSelection";
  var EDITOR_TEXTAREA_CLASS = "editor-textarea";
  var ENTER_HANDLER = "__dncMarkdownEnterHandler";
  var ENTER_DOTNET_REF = "__dncMarkdownEnterDotNetRef";
  var ENTER_PENDING = "__dncMarkdownEnterPending";
  var TASK_HANDLER = "__dncMarkdownTaskHandler";
  var TASK_INDEX = "__dncMarkdownTaskIndex";
  var TASK_DOTNET_REF = "__dncMarkdownTaskDotNetRef";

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
  // Without this, an old highlight remembered on blur would be used by Enter or a toolbar click
  // even though the caret has since moved.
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

  function insertPlainNewLine(textareaElement) {
    var value =
      typeof textareaElement.value === "string" ? textareaElement.value : "";
    var start =
      typeof textareaElement.selectionStart === "number"
        ? textareaElement.selectionStart
        : value.length;
    var end =
      typeof textareaElement.selectionEnd === "number"
        ? textareaElement.selectionEnd
        : start;

    if (typeof textareaElement.setRangeText === "function") {
      textareaElement.setRangeText("\n", start, end, "end");
    } else {
      textareaElement.value = value.slice(0, start) + "\n" + value.slice(end);
      textareaElement.selectionStart = start + 1;
      textareaElement.selectionEnd = start + 1;
    }

    textareaElement.dispatchEvent(new Event("input", { bubbles: true }));
  }

  return {
    /**
     * Current text and selection of the editor textarea.
     * Uses the selection remembered on blur when the live one has collapsed, so a
     * highlighted block survives the toolbar button's focus change.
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
     * Writes the formatted text back into the textarea and restores the selection.
     * Blazor re-renders the bound `value` right after this returns (which collapses the caret
     * to the end of the text), so the selection is applied twice: now, and once the render
     * batch has been flushed.
     */
    writeState: function (
      textareaElement,
      value,
      selectionStart,
      selectionEnd,
    ) {
      if (!isEditorTextarea(textareaElement)) {
        return;
      }

      textareaElement.value =
        value === undefined || value === null ? "" : value;
      textareaElement[SAVED_SELECTION] = null;

      setSelection(textareaElement, selectionStart, selectionEnd);
      setTimeout(function () {
        setSelection(textareaElement, selectionStart, selectionEnd);
      }, 0);
    },

    /**
     * Intercepts Enter in the editor textarea and lets the component insert the newline, so an
     * active list or task list continues on the next line. Shift+Enter keeps the browser default.
     */
    attachEnterHandler: function (textareaElement, dotNetRef) {
      if (!isEditorTextarea(textareaElement) || !dotNetRef) {
        return;
      }

      textareaElement[ENTER_DOTNET_REF] = dotNetRef;
      if (textareaElement[ENTER_HANDLER]) {
        return;
      }

      var handler = function (event) {
        if (
          event.key !== "Enter" ||
          event.isComposing ||
          event.shiftKey ||
          event.ctrlKey ||
          event.altKey ||
          event.metaKey
        ) {
          return;
        }

        event.preventDefault();
        var reference = textareaElement[ENTER_DOTNET_REF];
        if (reference && typeof reference.invokeMethodAsync === "function") {
          // Chain Enter edits so two quick key presses cannot both read the same old text.
          var previous = textareaElement[ENTER_PENDING] || Promise.resolve();
          var next = previous
            .then(function () {
              var currentReference = textareaElement[ENTER_DOTNET_REF] || reference;
              if (
                currentReference &&
                typeof currentReference.invokeMethodAsync === "function"
              ) {
                return currentReference.invokeMethodAsync("OnEnterKeyAsync");
              }

              insertPlainNewLine(textareaElement);
              return null;
            })
            .catch(function () {
              insertPlainNewLine(textareaElement);
            });

          textareaElement[ENTER_PENDING] = next;
          next.then(function () {
            if (textareaElement[ENTER_PENDING] === next) {
              textareaElement[ENTER_PENDING] = null;
            }
          });
        } else {
          insertPlainNewLine(textareaElement);
        }
      };

      textareaElement[ENTER_HANDLER] = handler;
      textareaElement.addEventListener("keydown", handler);
    },

    /**
     * Enables or disables the rendered task-list checkboxes and reports changes to the component.
     * Sanitized Markdown keeps task checkboxes disabled; enabling is opt-in so read-only viewers
     * stay non-interactive.
     */
    setTaskCheckboxesInteractive: function (previewElement, enabled, dotNetRef) {
      if (
        !previewElement ||
        typeof previewElement.querySelectorAll !== "function" ||
        (enabled && !dotNetRef)
      ) {
        return;
      }

      previewElement[TASK_DOTNET_REF] = enabled ? dotNetRef : null;
      var checkboxes = previewElement.querySelectorAll(
        'li.task-list-item input[type="checkbox"]',
      );

      for (var i = 0; i < checkboxes.length; i++) {
        var checkbox = checkboxes[i];

        if (!enabled) {
          checkbox.disabled = true;
          checkbox.setAttribute("disabled", "disabled");
          if (checkbox[TASK_HANDLER]) {
            checkbox.removeEventListener("change", checkbox[TASK_HANDLER]);
            checkbox[TASK_HANDLER] = null;
          }
          continue;
        }

        checkbox.removeAttribute("disabled");
        checkbox.disabled = false;
        checkbox[TASK_INDEX] = i;
        checkbox.setAttribute("data-dnc-task-index", String(i));

        if (checkbox[TASK_HANDLER]) {
          continue;
        }

        var handler = function (event) {
          var box = event.currentTarget;
          var index =
            typeof box[TASK_INDEX] === "number"
              ? box[TASK_INDEX]
              : parseInt(box.getAttribute("data-dnc-task-index") || "0", 10);
          var reference = previewElement[TASK_DOTNET_REF];
          if (reference && typeof reference.invokeMethodAsync === "function") {
            reference
              .invokeMethodAsync("OnTaskCheckboxToggledAsync", index, box.checked)
              .catch(function () {});
          }
        };

        checkbox[TASK_HANDLER] = handler;
        checkbox.addEventListener("change", handler);
      }
    },
  };
})();
