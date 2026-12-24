export function saveDownloadedFile(blob, filename) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename || 'tep-dinh-kem';
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
