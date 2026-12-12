import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiError, Problem } from '../../core/api';

/**
 * Run 4 R4b (PMS-18, K61): a server-written CSV (the PM export with the list filters, the import template) saved through a blob link. The file
 * name comes from Content-Disposition, else the fallback. Answers the X-Export-Notice header (a capped export), or null. Lazy: only the scheduling chunk imports it.
 */
export async function downloadCsv(http: HttpClient, path: string, query: Record<string, string | null | undefined>, fallback: string): Promise<string | null> {
  let params = new HttpParams();
  for (const [k, v] of Object.entries(query)) if (v !== null && v !== undefined && v !== '') params = params.set(k, v);
  try {
    const res = await firstValueFrom(http.get('/api/v1' + path, { params, observe: 'response', responseType: 'blob' }));
    const disposition = res.headers.get('Content-Disposition') ?? '';
    const name = /filename\*=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition)?.[1] ?? /filename="?([^";]+)"?/i.exec(disposition)?.[1] ?? fallback;
    // Run 7 R3: a browser (or test DOM) without object URLs saves nothing rather than failing
    if (typeof URL.createObjectURL !== 'function') return res.headers.get('X-Export-Notice');
    const url = URL.createObjectURL(res.body ?? new Blob([], { type: 'text/csv' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = decodeURIComponent(name);
    a.style.display = 'none';
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    // Run 4 R6b (K123): the server's cap notice of a capped export (X-Export-Notice), for the caller to show
    return res.headers.get('X-Export-Notice');
  } catch (e) {
    // review fix round 2 (38): the problem body of a refusal (a blob for this request) is kept, so the server's detail is shown
    if (e instanceof HttpErrorResponse) {
      let body: unknown = null;
      try {
        const t = e.error instanceof Blob ? await e.error.text() : typeof e.error === 'string' ? e.error : null;
        body = t ? JSON.parse(t) : e.error ?? null;
      } catch {
        body = null; // not JSON: the status alone
      }
      const problem = body && typeof body === 'object' && 'status' in body && 'title' in body ? (body as Problem) : null;
      throw new ApiError(e.status, problem, body);
    }
    throw e;
  }
}
