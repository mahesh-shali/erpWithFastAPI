import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { today } from '../inventory/format';
import { toCsv } from './csv';

export const startYear = (date: string) => Number(date.slice(0, 4)) - (Number(date.slice(5, 7)) >= 4 ? 0 : 1);
const yearLabel = (y: number) => `${y}-${String((y + 1) % 100).padStart(2, '0')}`;
/** A whole financial year, up to today in the current one. */
export const yearRange = (y: number) => ({ from: `${y}-04-01`, to: y === startYear(today()) ? today() : `${y + 1}-03-31` });

export const csvFile = (what: string, dates: string, rows: (string | number | null)[][]) =>
  ({ fileName: `${what.replace(/[^\p{L}\p{N}]+/gu, '_')}_${dates}.csv`, contentType: 'text/csv', content: toCsv(rows) });

/** Two dates inside one financial year, kept in the address so Back returns to them; other address parts stay. */
export function usePeriod() {
  const [params, setParams] = useSearchParams();
  const start = yearRange(startYear(today()));
  // The address has the dates; a half-typed (empty) one waits here until it is complete.
  const [typing, setTyping] = useState<typeof start | null>(null);
  const range = typing ?? { from: params.get('from') ?? start.from, to: params.get('to') ?? start.to };
  const ready = range.from !== '' && range.to !== '';
  const change = (r: Partial<typeof range>) => {
    const next = { ...range, ...r };
    const complete = next.from !== '' && next.to !== '';
    setTyping(complete ? null : next);
    if (complete) setParams((p) => ({ ...Object.fromEntries(p), ...next }), { replace: true });
  };
  return { ...range, ready, change };
}

export function YearSelect({ year, onChange }: { year: number; onChange: (year: number) => void }) {
  const thisYear = startYear(today());
  return (
    <label>Financial year
      <select aria-label="Financial year" value={year} onChange={(e) => onChange(Number(e.target.value))}>
        {[...new Set([...Array.from({ length: 6 }, (_, i) => thisYear - i), year])].sort((a, b) => b - a).map((y) => <option key={y} value={y}>{yearLabel(y)}</option>)}
      </select>
    </label>
  );
}

export function PeriodFields({ from, to, ready, change }: ReturnType<typeof usePeriod>) {
  const year = startYear(ready ? from : today());
  return (
    <>
      <YearSelect year={year} onChange={(y) => change(yearRange(y))} />
      <label>From<input type="date" min={`${year}-04-01`} max={to} value={from} onChange={(e) => change({ from: e.target.value })} /></label>
      <label>To<input type="date" min={from} max={`${year + 1}-03-31`} value={to} onChange={(e) => change({ to: e.target.value })} /></label>
    </>
  );
}
