/**
 * DotNetCloud email notification sound.
 * Plays a short chime when a new email arrives. A single shared Audio element is reused so rapid
 * deliveries restart the sound instead of stacking overlapping playback.
 */
(function () {
  "use strict";

  var _audio = null;

  window.dotnetcloudEmailSound = {
    /**
     * Play the new-mail chime once. Restarts the sound if already playing.
     */
    playNewMail: function () {
      try {
        if (!_audio) {
          _audio = new Audio();
          _audio.preload = "auto";
        }

        // Relative to the frame's own base (<base href="./">): the module host serves both the
        // document and its assets under /apps/dotnetcloud.email/ via the core proxy.
        _audio.src = "sounds/email_received.mp3";
        _audio.volume = 0.7;
        _audio.currentTime = 0;

        var playPromise = _audio.play();
        if (playPromise) {
          playPromise.catch(function () {
            // Autoplay blocked by the browser (no prior user gesture).
            // Ignored — the next message after an interaction will play.
          });
        }
      } catch (ex) {
        // Sound is best-effort: never let a failed ding break the mail view.
        console.debug("[email-sound] play error:", ex);
      }
    },
  };
})();
