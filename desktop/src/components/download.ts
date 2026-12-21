import type { ExportFile } from '../api/client';

/** Saves a file the API made. A same-origin blob: works under the web CSP and in the desktop app, which asks where to save it. */
export function saveFile(file: ExportFile) {
  const blob = file.base64
    ? new Blob([Uint8Array.from(atob(file.content), (c) => c.charCodeAt(0))], { type: file.contentType })
    : new Blob([file.content], { type: `${file.contentType};charset=utf-8` });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = file.fileName;
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 60_000); // the browser may still be reading it
}
