// Admin CLI (dncc) Server-Sent-Events stream pump.
//
// Blazor WebAssembly HttpClient cannot surface a streaming response body, so the browser fetch
// pump lives here (same approach as the module stream client). Each `data:` payload is forwarded
// to .NET as a JSON string; heartbeat `: ping` comments keep reverse proxies from timing out.
(function () {
  'use strict';

  var active = null;

  function stop() {
    if (!active) {
      return;
    }

    var controller = active;
    active = null;
    try {
      controller.abort();
    } catch (e) {
      // Ignore.
    }
  }

  function start(url, dotNetRef) {
    stop();

    var controller = new AbortController();
    active = controller;

    fetch(url, {
      method: 'GET',
      credentials: 'same-origin',
      headers: { Accept: 'text/event-stream' },
      signal: controller.signal,
    })
      .then(function (response) {
        if (!response.ok || !response.body) {
          if (active === controller) {
            dotNetRef.invokeMethodAsync('OnStreamFailed', response.status);
          }
          return null;
        }

        var reader = response.body.getReader();
        var decoder = new TextDecoder();
        var buffer = '';

        function pump() {
          return reader.read().then(function (result) {
            if (result.done) {
              return;
            }

            buffer += decoder.decode(result.value, { stream: true });

            var boundary;
            while ((boundary = buffer.indexOf('\n\n')) >= 0) {
              var rawEvent = buffer.slice(0, boundary);
              buffer = buffer.slice(boundary + 2);

              var dataLines = [];
              rawEvent.split('\n').forEach(function (line) {
                var trimmed = line.replace(/\r$/, '');
                if (trimmed.indexOf('data:') === 0) {
                  dataLines.push(trimmed.slice(5).trim());
                }
              });

              if (dataLines.length > 0) {
                dotNetRef.invokeMethodAsync('OnStreamEvent', dataLines.join('\n'));
              }
            }

            return pump();
          });
        }

        return pump();
      })
      .catch(function (error) {
        if (error && error.name === 'AbortError') {
          return;
        }

        if (active === controller) {
          dotNetRef.invokeMethodAsync('OnStreamFailed', 0);
        }
      })
      .then(function () {
        // An aborted/superseded stream clears active first and must not report completion.
        if (active !== controller) {
          return;
        }

        active = null;
        dotNetRef.invokeMethodAsync('OnStreamCompleted');
      });
  }

  function scrollToBottom(element) {
    if (element) {
      element.scrollTop = element.scrollHeight;
    }
  }

  function setInputValue(element, value) {
    if (element) {
      element.value = value == null ? '' : String(value);
    }
  }

  window.dncAdminCliStream = {
    start: start,
    stop: stop,
    scrollToBottom: scrollToBottom,
    setInputValue: setInputValue,
  };
})();
