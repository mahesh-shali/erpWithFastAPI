/**
 * GST states and union territories, suggested on every State field: the state decides CGST + SGST or IGST. The API saves
 * "MH", "27" or "maharashtra" as "Maharashtra" (Domain/IndianStates.cs; change both). Other text is allowed (foreign addresses).
 */
export const INDIAN_STATES = [
  'Andaman and Nicobar Islands', 'Andhra Pradesh', 'Arunachal Pradesh', 'Assam', 'Bihar', 'Chandigarh', 'Chhattisgarh',
  'Dadra and Nagar Haveli and Daman and Diu', 'Delhi', 'Goa', 'Gujarat', 'Haryana', 'Himachal Pradesh', 'Jammu and Kashmir',
  'Jharkhand', 'Karnataka', 'Kerala', 'Ladakh', 'Lakshadweep', 'Madhya Pradesh', 'Maharashtra', 'Manipur', 'Meghalaya', 'Mizoram',
  'Nagaland', 'Odisha', 'Puducherry', 'Punjab', 'Rajasthan', 'Sikkim', 'Tamil Nadu', 'Telangana', 'Tripura', 'Uttar Pradesh',
  'Uttarakhand', 'West Bengal',
];

export const STATE_LIST_ID = 'indian-state-list';

/** Put once next to an <input list={STATE_LIST_ID}>. */
export function IndianStateList() {
  return <datalist id={STATE_LIST_ID}>{INDIAN_STATES.map((s) => <option key={s} value={s} />)}</datalist>;
}
