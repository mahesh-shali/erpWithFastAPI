import { useEffect, useState } from 'react';
import { api, type TermKind } from '../api/client';

const List = ({ id, texts }: { id: string; texts: string[] }) => <datalist id={id}>{texts.map((t) => <option key={t} value={t} />)}</datalist>;

// Suggestions only: if a list can't be loaded the field still takes typed text, so load errors are ignored.

export const termListId = (kind: TermKind) => `${kind.toLowerCase()}-terms-list`;

/** <datalist> of the active standard terms (Master › General › Terms & Conditions); use with list={termListId(kind)}. */
export function TermList({ kind }: { kind: TermKind }) {
  const [texts, setTexts] = useState<string[]>([]);
  useEffect(() => {
    let alive = true;
    api.terms(kind, true).then((rows) => alive && setTexts(rows.map((t) => t.text))).catch(() => undefined);
    return () => { alive = false; };
  }, [kind]);
  return <List id={termListId(kind)} texts={texts} />;
}

export const REASON_LIST_ID = 'rejection-reason-list';

/** <datalist> of the active rejection reasons (Master › General › Rejection Reasons). */
export function RejectionReasonList() {
  const [texts, setTexts] = useState<string[]>([]);
  useEffect(() => {
    let alive = true;
    api.rejectionReasons(true).then((rows) => alive && setTexts(rows.map((r) => r.name))).catch(() => undefined);
    return () => { alive = false; };
  }, []);
  return <List id={REASON_LIST_ID} texts={texts} />;
}
