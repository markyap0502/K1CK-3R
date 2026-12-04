mergeInto(LibraryManager.library, {
  KickerCopyText: function (textPointer) {
    var text = UTF8ToString(textPointer);
    var request = (Module.kickerClipboardRequest || 0) + 1;
    Module.kickerClipboardRequest = request;
    Module.kickerClipboardResult = 0;
    if (!window.isSecureContext || !navigator.clipboard || !navigator.clipboard.writeText) {
      Module.kickerClipboardResult = -1;
      return;
    }
    try {
      navigator.clipboard.writeText(text).then(function () {
        if (Module.kickerClipboardRequest === request) Module.kickerClipboardResult = 1;
      }, function () {
        if (Module.kickerClipboardRequest === request) Module.kickerClipboardResult = -1;
      });
    } catch (error) {
      Module.kickerClipboardResult = -1;
    }
  },
  KickerClipboardState: function () {
    return Module.kickerClipboardResult || 0;
  },
  KickerHasPointerLock: function () {
    return document.pointerLockElement === Module.canvas ? 1 : 0;
  }
});
