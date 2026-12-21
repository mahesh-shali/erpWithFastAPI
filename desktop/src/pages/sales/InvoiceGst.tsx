import QRCode from 'qrcode';
import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { api, type EWayBillRequest, type GstDocument, type InvoiceGst, type SalesInvoice } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { usePermissions } from '../../auth/PermissionsContext';
import { IndianStateList, STATE_LIST_ID } from '../../components/IndianStates';
import { errorText } from '../inventory/format';
import { DocPill, useDocAction } from './shared';

const PAGE = 'sales-invoices';
export const BILLING_ROUTE = '/settings/billing';
const REASONS = ['Duplicate', 'Data entry mistake', 'Order cancelled', 'Others'];
const when = (iso: string) => new Date(iso).toLocaleString('en-IN', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Kolkata' });

/** The E-Invoice and E-Way Bill buttons of an invoice. Without the plan they are shown locked and lead to the plans. */
export function InvoiceGstPanel({ invoice }: { invoice: SalesInvoice }) {
  const { can } = usePermissions();
  const { user } = useAuth();
  const [gst, setGst] = useState<InvoiceGst | null>(null);
  const [form, setForm] = useState<'eway' | 'cancel-irn' | 'cancel-ewb' | null>(null);
  const { busy, error, setError, notice, act } = useDocAction();

  const load = useCallback(() => api.invoiceGst(invoice.id).then(setGst).catch((e) => setError(errorText(e))), [invoice.id, setError]);
  useEffect(() => { void load(); }, [load, invoice.status]);

  if (!gst) return error ? <p role="alert" className="error">{error}</p> : null;
  const issued = invoice.status === 'Submitted';
  const isAdmin = user?.role === 'SuperAdmin' || user?.role === 'Admin';
  const live = (d: GstDocument | null) => d?.status === 'Generated' || d?.status === 'Pending';
  const done = (g: InvoiceGst) => { setGst(g); setForm(null); };
  // A refusal is recorded on the document too: show it from there.
  const run = (label: string, work: () => Promise<InvoiceGst>) => act(label, async () => {
    try { return await work(); } catch (e) { await load(); throw e; }
  }, done);

  const button = (label: string, unlocked: boolean, doc: GstDocument | null, onClick: () => void) => {
    if (!can(PAGE, 'update') || doc?.status === 'Generated') return null;
    if (!unlocked)
      return isAdmin
        ? <Link className="button locked" to={BILLING_ROUTE} title="Needs the Pro or Pro Max plan">🔒 {label}</Link>
        : <button type="button" disabled title="Needs the Pro or Pro Max plan: ask your administrator">🔒 {label}</button>;
    return (
      <button type="button" disabled={busy || !issued || !gst.ready} onClick={onClick}
        title={issued ? undefined : 'Issue the invoice first'}>{doc?.status === 'Pending' ? `Try ${label} again` : label}</button>
    );
  };
  const locked = !gst.eInvoiceUnlocked || !gst.eWayBillUnlocked;

  return (
    <section className="card gst-docs" aria-label="E-invoice and e-way bill">
      <div className="row-actions">
        {button('E-Invoice', gst.eInvoiceUnlocked, gst.eInvoice, () =>
          confirm(`Register ${invoice.number} as an e-invoice? The portal accepts each invoice number once.`)
          && void run('Sent to the e-invoice portal.', () => api.generateEInvoice(invoice.id)))}
        {button('E-Way Bill', gst.eWayBillUnlocked, gst.eWayBill, () => setForm(form === 'eway' ? null : 'eway'))}
        {gst.testMode && <span className="tag warn">Test mode: no legal value</span>}
      </div>
      {locked && <p className="hint">E-invoices and e-way bills need the Pro or Pro Max plan.{!isAdmin && ' Ask your administrator to upgrade.'}</p>}
      {!locked && !gst.ready && <p className="hint">Connect your GST provider account in {isAdmin ? <Link to={BILLING_ROUTE}>Settings › Plan &amp; billing</Link> : 'Settings › Plan & billing'} first.</p>}
      {!locked && gst.ready && invoice.status === 'Draft' && <p className="hint">Issue the invoice first.</p>}
      {error && <p role="alert" className="error">{error}</p>}
      {notice && <p role="status" className="ok">{notice}</p>}
      <DocumentRow doc={gst.eInvoice} onCancel={can(PAGE, 'delete') ? () => setForm('cancel-irn') : undefined} />
      <DocumentRow doc={gst.eWayBill} onCancel={can(PAGE, 'delete') ? () => setForm('cancel-ewb') : undefined} />
      {form === 'eway' && !(live(gst.eWayBill) && gst.eWayBill?.status === 'Generated') && (
        <EWayBillForm invoice={invoice} needsPlace={gst.needsDeliveryPlace} busy={busy} onClose={() => setForm(null)}
          onSubmit={(r) => void run('Sent to the e-way bill portal.', () => api.generateEWayBill(invoice.id, r))} />
      )}
      {form === 'cancel-irn' && <CancelForm what="e-invoice" busy={busy} onClose={() => setForm(null)}
        onSubmit={(reason, remarks) => void run('E-invoice cancelled.', () => api.cancelEInvoice(invoice.id, reason, remarks))} />}
      {form === 'cancel-ewb' && <CancelForm what="e-way bill" busy={busy} onClose={() => setForm(null)}
        onSubmit={(reason, remarks) => void run('E-way bill cancelled.', () => api.cancelEWayBill(invoice.id, reason, remarks))} />}
    </section>
  );
}

function DocumentRow({ doc, onCancel }: { doc: GstDocument | null; onCancel?: () => void }) {
  if (!doc) return null;
  const withinDay = doc.registeredAt !== null && Date.now() - new Date(doc.registeredAt).getTime() < 24 * 3600_000;
  return (
    <div className="gst-doc">
      <p><strong>{doc.kind}</strong> <DocPill status={doc.status} /> {doc.isTest && <span className="tag warn">Test</span>}</p>
      {doc.number && <p className="gst-number">{doc.kind === 'E-Invoice' ? 'IRN ' : 'No. '}{doc.number}</p>}
      <p className="hint">{[doc.ackNo && `Ack. no. ${doc.ackNo}`, doc.registeredAt && when(doc.registeredAt), doc.validUntil && `valid until ${when(doc.validUntil)}`,
        doc.transport, doc.cancelReason && `Cancelled (${doc.cancelReason})`].filter(Boolean).join(' · ')}</p>
      {doc.error && (doc.status === 'Failed' || doc.status === 'Pending') && <p className="error">{doc.error}</p>}
      {doc.status === 'Generated' && withinDay && onCancel && (
        <button type="button" className="link danger" onClick={onCancel}>Cancel {doc.kind.toLowerCase()}</button>
      )}
    </div>
  );
}

function EWayBillForm({ invoice, needsPlace, busy, onSubmit, onClose }: {
  invoice: SalesInvoice; needsPlace: boolean; busy: boolean; onSubmit: (r: EWayBillRequest) => void; onClose: () => void;
}) {
  const [f, setF] = useState({ mode: 'Road' as EWayBillRequest['mode'], distance: '0', vehicle: '', odc: false, transporterId: '', transporterName: '',
    docNo: '', docDate: '' });
  const [elsewhere, setElsewhere] = useState(needsPlace);
  const [place, setPlace] = useState({ address: (needsPlace && invoice.shippingAddress?.replace(/\s*\n\s*/g, ', ').slice(0, 100)) || '', city: '', postalCode: '', state: '' });
  const text = (v: string) => v.trim() || null;
  const road = f.mode === 'Road';

  function submit(e: FormEvent) {
    e.preventDefault();
    onSubmit({
      mode: f.mode, distanceKm: Number(f.distance) || 0, vehicleNo: road ? text(f.vehicle) : null, overDimensional: road && f.odc,
      transporterId: text(f.transporterId), transporterName: text(f.transporterName), transportDocNo: text(f.docNo), transportDocDate: f.docDate || null,
      deliverTo: elsewhere ? { address: place.address.trim(), city: place.city.trim(), postalCode: place.postalCode.trim(), state: place.state.trim() } : null,
    });
  }
  return (
    <form onSubmit={submit} aria-label="E-way bill">
      <fieldset disabled={busy} className="form-grid">
        <label>Transport by
          <select value={f.mode} onChange={(e) => setF({ ...f, mode: e.target.value as EWayBillRequest['mode'] })}>
            {['Road', 'Rail', 'Air', 'Ship'].map((m) => <option key={m}>{m}</option>)}
          </select>
        </label>
        <label>Distance (km)<input type="number" min={0} max={4000} required value={f.distance} onChange={(e) => setF({ ...f, distance: e.target.value })} />
          <span className="hint">0 = worked out from the PIN codes</span></label>
        {road && <label>Vehicle no.<input maxLength={20} placeholder="MH12AB1234" value={f.vehicle} required={!f.transporterId.trim()}
          onChange={(e) => setF({ ...f, vehicle: e.target.value })} /></label>}
        <label>Transporter GSTIN / ID<input minLength={15} maxLength={15} value={f.transporterId} onChange={(e) => setF({ ...f, transporterId: e.target.value })} /></label>
        <label>Transporter name<input maxLength={100} value={f.transporterName} onChange={(e) => setF({ ...f, transporterName: e.target.value })} /></label>
        <label>Transport document no.<input maxLength={15} required={!road} value={f.docNo} onChange={(e) => setF({ ...f, docNo: e.target.value })} /></label>
        <label>Transport document date<input type="date" required={!road} min={invoice.invoiceDate} value={f.docDate} onChange={(e) => setF({ ...f, docDate: e.target.value })} /></label>
        {road && <label className="check"><input type="checkbox" checked={f.odc} onChange={(e) => setF({ ...f, odc: e.target.checked })} /> Over-dimensional cargo</label>}
        {!needsPlace && <label className="check"><input type="checkbox" checked={elsewhere} onChange={(e) => setElsewhere(e.target.checked)} /> Deliver to another place than the billing address</label>}
        {elsewhere && (
          <>
            <label>Delivery address<input required minLength={3} maxLength={100} value={place.address} onChange={(e) => setPlace({ ...place, address: e.target.value })} /></label>
            <label>Delivery city<input required minLength={3} maxLength={50} value={place.city} onChange={(e) => setPlace({ ...place, city: e.target.value })} /></label>
            <label>Delivery PIN code<input required pattern="[1-9][0-9]{5}" inputMode="numeric" value={place.postalCode} onChange={(e) => setPlace({ ...place, postalCode: e.target.value })} /></label>
            <label>Delivery state<input required maxLength={100} list={STATE_LIST_ID} value={place.state} onChange={(e) => setPlace({ ...place, state: e.target.value })} /><IndianStateList /></label>
          </>
        )}
      </fieldset>
      <div className="row-actions">
        <button disabled={busy}>{busy ? 'Sending…' : 'Generate e-way bill'}</button>
        <button type="button" className="link" onClick={onClose}>Close</button>
      </div>
    </form>
  );
}

function CancelForm({ what, busy, onSubmit, onClose }: { what: string; busy: boolean; onSubmit: (reason: string, remarks: string) => void; onClose: () => void }) {
  const [reason, setReason] = useState(REASONS[1]);
  const [remarks, setRemarks] = useState('');
  return (
    <form onSubmit={(e) => { e.preventDefault(); onSubmit(reason, remarks.trim()); }} aria-label={`Cancel ${what}`}>
      <fieldset disabled={busy} className="form-grid">
        <label>Reason<select value={reason} onChange={(e) => setReason(e.target.value)}>{REASONS.map((r) => <option key={r}>{r}</option>)}</select></label>
        <label>Remarks<input required minLength={3} maxLength={60} value={remarks} onChange={(e) => setRemarks(e.target.value)} /></label>
      </fieldset>
      {what === 'e-invoice' && <p className="hint">The invoice number can't be registered again afterwards: cancel the invoice too and make a new one.</p>}
      <div className="row-actions">
        <button className="danger" disabled={busy}>Cancel this {what}</button>
        <button type="button" className="link" onClick={onClose}>Keep it</button>
      </div>
    </form>
  );
}

/** IRN with its QR code and the e-way bill number, printed above every invoice layout (the QR code is a legal requirement). */
export function PrintedGstDetails({ eInvoice, eWayBill }: { eInvoice?: GstDocument | null; eWayBill?: GstDocument | null }) {
  const [qr, setQr] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const irn = eInvoice?.status === 'Generated' ? eInvoice : null;
  const ewb = eWayBill?.status === 'Generated' ? eWayBill : null;
  const signed = irn?.signedQr ?? null;
  useEffect(() => {
    setQr(null);
    setFailed(false);
    if (signed) QRCode.toDataURL(signed, { errorCorrectionLevel: 'L', margin: 1, width: 400 }).then(setQr).catch(() => setFailed(true));
  }, [signed]);
  if (!irn && !ewb) return null;
  return (
    <section className="gst-print" aria-label="GST registration">
      <div>
        {irn && <p><strong>IRN:</strong> <span className="gst-number">{irn.number}</span></p>}
        {irn && <p><strong>Ack. no.:</strong> {irn.ackNo} {irn.registeredAt && <>· {when(irn.registeredAt)}</>}</p>}
        {ewb && <p><strong>E-way bill no.:</strong> {ewb.number} {ewb.validUntil && <>· valid until {when(ewb.validUntil)}</>}</p>}
        {(irn?.isTest || ewb?.isTest) && <p><strong>TEST DOCUMENT: NO LEGAL VALUE</strong></p>}
        {failed && <p role="alert" className="error no-print">The e-invoice QR code could not be drawn. Don't send this print.</p>}
      </div>
      {qr && <img src={qr} alt="E-invoice QR code" />}
    </section>
  );
}
