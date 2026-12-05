// Turns the drop zone into a file source. The file is read in the browser and
// handed to .NET as bytes; nothing is sent over the network.
export function enable(elementId, dotNetRef, maxBytes) {
  const zone = document.getElementById(elementId);

  if (!zone) {
    return;
  }

  const stop = (event) => {
    event.preventDefault();
    event.stopPropagation();
  };

  zone.addEventListener("dragenter", (event) => {
    stop(event);
    zone.classList.add("is-dragging");
  });

  zone.addEventListener("dragover", (event) => {
    stop(event);
    zone.classList.add("is-dragging");
  });

  zone.addEventListener("dragleave", (event) => {
    stop(event);
    zone.classList.remove("is-dragging");
  });

  zone.addEventListener("drop", async (event) => {
    stop(event);
    zone.classList.remove("is-dragging");

    const file = event.dataTransfer?.files?.[0];

    if (!file) {
      return;
    }

    // Check before reading: a hundred megabyte file should never be pulled
    // into the tab just to be rejected.
    if (file.size > maxBytes) {
      await dotNetRef.invokeMethodAsync("OnFileTooLarge", file.name, file.size);
      return;
    }

    const bytes = new Uint8Array(await file.arrayBuffer());
    await dotNetRef.invokeMethodAsync("OnFileDropped", file.name, bytes);
  });
}
