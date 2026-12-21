import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type BankAccountLookup, type MoneyKind, type SettlementKind } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { errorText } from '../inventory/format';
import { BILL_ROUTE } from '../purchase/routes';
import { BILLING_ROUTE } from '../sales/InvoiceGst';
import { INVOICE_ROUTE, LABOUR_INVOICE_ROUTE } from '../sales/shared';

export const ACCOUNTS_ROUTE = '/accounts/bank-accounts';
export const STATEMENT_ROUTE = '/accounts/bank-transactions';
export const EXPENSE_BILL_ROUTE = '/accounts/expense-bills';
export const MONEY_ROUTE: Record<MoneyKind, string> = { receipts: '/cash-flow/receipts', payments: '/cash-flow/payments' };

/** The documents money is set against: where they open, and the page whose Read right that needs. */
export const DOCUMENTS: Record<SettlementKind, { route: string; page: string }> = {
  'sales-invoice': { route: INVOICE_ROUTE, page: 'sales-invoices' },
  'labour-invoice': { route: LABOUR_INVOICE_ROUTE, page: 'labour-work-invoices' },
  'purchase-bill': { route: BILL_ROUTE, page: 'purchase-bills' },
  'expense-bill': { route: EXPENSE_BILL_ROUTE, page: 'expense-bills' },
};

export const MODES = ['NEFT', 'RTGS', 'IMPS', 'UPI', 'Cheque', 'Card', 'Cash', 'Auto debit'];
// Suggestions only: any text can be typed.
export const EXPENSE_HEADS = ['Rent', 'Electricity', 'Telephone and internet', 'Transport', 'Repairs and maintenance', 'Professional fees', 'Insurance',
  'Salaries and wages', 'Travel', 'Printing and stationery', 'Bank charges', 'Taxes and duties'];
export const INCOME_HEADS = ['Interest received', 'Scrap sales', 'Rent received', 'Commission received', 'Capital introduced', 'Loan received'];

export const r2 = (v: number) => Math.round((v + Number.EPSILON) * 100) / 100;
export const n = (s: string) => Number(s) || 0;

/** The accounts for a picker, and whether the plan lets anything be recorded (null while loading). */
export function useAccounts() {
  const [state, setState] = useState<{ accounts: BankAccountLookup[]; canRecord: boolean | null; accountsError: string | null }>({
    accounts: [], canRecord: null, accountsError: null,
  });
  useEffect(() => {
    let alive = true;
    api.bankAccountLookup().then((d) => alive && setState({ ...d, accountsError: null }))
      .catch((e) => alive && setState((s) => ({ ...s, accountsError: errorText(e) })));
    return () => { alive = false; };
  }, []);
  return state;
}

export function PlanNeeded() {
  const { user } = useAuth();
  const isAdmin = user?.role === 'SuperAdmin' || user?.role === 'Admin';
  return (
    <section className="card" aria-label="Plan needed">
      <h2>🔒 Recording bank transactions needs Pro Max</h2>
      <p>With it you book expense bills, pay bills, record receipts and follow your bank accounts. Anything recorded before stays here.</p>
      {isAdmin ? <Link className="button" to={BILLING_ROUTE}>See the plans</Link> : <p className="hint">Ask your administrator to upgrade.</p>}
    </section>
  );
}
