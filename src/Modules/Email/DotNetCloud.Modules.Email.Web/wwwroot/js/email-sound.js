/**
 * DotNetCloud email notification sound.
 * Plays a short chime when a new email arrives. A single shared Audio element is reused so rapid
 * deliveries restart the sound instead of stacking overlapping playback.
 */
(function () {
  "use strict";

  var _audio = null;

  function audioElement() {
    if (!_audio) {
      _audio = new Audio();
      _audio.preload = "auto";
      // Relative to the frame's own base (<base href="./">): the module host serves both the
      // document and its assets under /apps/dotnetcloud.email/ via the core proxy.
      _audio.src = "sounds/email_received.mp3";
      _audio.volume = 0.7;
    }

    return _audio;
  }

  // The module UI runs in a sandboxed iframe with an opaque origin. Chrome allows an opaque-origin
  // frame to play audio without a gesture only because the host delegates allow="autoplay";
  // browsers that ignore that delegation (Safari) still need one interaction inside the frame.
  // Playing the shared element muted on the first interaction unlocks it for later chimes.
  function unlock() {
    document.removeEventListener("pointerdown", unlock, true);
    document.removeEventListener("keydown", unlock, true);
    try {
      var audio = audioElement();
      audio.muted = true;
      var playPromise = audio.play();
      if (playPromise) {
        playPromise
          .then(function () {
            audio.pause();
            audio.currentTime = 0;
            audio.muted = false;
          })
          .catch(function () {
            audio.muted = false;
          });
      } else {
        audio.muted = false;
      }
    } catch (ex) {
      console.debug("[email-sound] unlock error:", ex);
    }
  }

  document.addEventListener("pointerdown", unlock, true);
  document.addEventListener("keydown", unlock, true);

  window.dotnetcloudEmailSound = {
    /**
     * Play the new-mail chime once. Restarts the sound if already playing.
     */
    playNewMail: function () {
      try {
        var audio = audioElement();
        audio.muted = false;
        audio.currentTime = 0;

        var playPromise = audio.play();
        if (playPromise) {
          playPromise.catch(function () {
            // Autoplay blocked by the browser (no delegated autoplay and no interaction yet).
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
