/** Describes a session's client from its User-Agent ("ERP-Desktop/1.0.0 (win32) …" or a browser). */
export function deviceLabel(ua: string | null): string {
  if (!ua) return 'Unknown device';
  const desktop = /ERP-Desktop\/([\d.]+) \((\w+)\)/.exec(ua);
  if (desktop) {
    const os = { win32: 'Windows', darwin: 'macOS', linux: 'Linux' }[desktop[2]] ?? desktop[2];
    return `Desktop app ${desktop[1]} on ${os}`;
  }
  if (/k6\//.test(ua)) return 'Load test (k6)';
  const browser = /(Edg|Firefox|Chrome|Safari)\//.exec(ua)?.[1];
  return browser ? `${browser === 'Edg' ? 'Edge' : browser} browser` : ua.slice(0, 60);
}
