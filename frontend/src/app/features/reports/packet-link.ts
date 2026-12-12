/**
 * Run 6 R4b (RPT-17 shortcut, K330): the "Request packet" link of the work order, asset and PM schedule screens, shown only when the record
 * view's canRequestPacket is true (the server's decision: records.export on all sites and reports.export; never computed in the browser). It
 * opens the packets page with the record handed over (?record=<type>:<id>); the page does the request. Imported by lazy screens only.
 */
export const packetLink = {
  label: 'Request packet',
  route: '/reports/packets',
  query: (type: 'work_order' | 'asset' | 'pm_schedule', id: string) => ({ record: `${type}:${id}` }),
};
