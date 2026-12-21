/**
 * Text for Excel: UTF-8 with its mark, so names in any script arrive intact. A text that Excel would run as a formula
 * (a customer can be called "=1+1") gets an apostrophe in front; numbers stay numbers.
 */
export const toCsv = (rows: (string | number | null)[][]) => '﻿' + rows.map((r) => r.map((v) => {
  if (v === null) return '';
  if (typeof v === 'number') return String(v);
  const s = /^[=+\-@\t\r]/.test(v) ? `'${v}` : v;
  return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}).join(',')).join('\r\n');
