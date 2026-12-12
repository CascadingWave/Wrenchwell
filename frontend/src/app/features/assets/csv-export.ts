import { HttpClient } from '@angular/common/http';
import { ApiError } from '../../core/api';
import { downloadCsv } from '../reports/reports-r3';

/**
 * Run 7 R3 (ONB-R7-6): a list's Export CSV through the API client, saved through a blob link, so a refusal (422 export_too_large, a site
 * outside the caller's view) is visible on the page and no file is saved. Answers null when the file was saved, else the words to show:
 * errors.file, else the server's detail, else the fallback. Lazy: only the asset and location chunks import it.
 */
export async function exportCsv(http: HttpClient, path: string, query: Record<string, string | null | undefined>, fallback: string): Promise<string | null> {
  try {
    await downloadCsv(http, path, query);
    return null;
  } catch (x) {
    if (!(x instanceof ApiError)) throw x;
    const body = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
    return x.fieldErrors()['file'] || x.problem?.detail || (typeof body['detail'] === 'string' ? (body['detail'] as string) : '') || fallback;
  }
}
