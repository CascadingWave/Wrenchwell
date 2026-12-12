import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiError, Problem } from '../../core/api';
import { CLIENT_OPERATION_HEADER } from './client-id';

/**
 * Run 3 R4b: the technician screens' writes that carry a client operation id (X-Client-Operation-Id) on PUT as well as POST
 * (step results, safety acknowledgement, signatures; MOB-08/MOB-25: a retry of the same attempt stores exactly one result).
 * Kept apart from core/api.ts on purpose: this file is only reached from lazily loaded screens, so the initial bundle does
 * not grow. Failures become the same ApiError the rest of the app reads.
 */
@Injectable({ providedIn: 'root' })
export class OpApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1';

  put<T>(path: string, body: unknown, op: string): Promise<T> {
    return this.call(this.http.put<T>(this.base + path, body, { headers: { [CLIENT_OPERATION_HEADER]: op } }));
  }

  post<T>(path: string, body: unknown, op: string): Promise<T> {
    return this.call(this.http.post<T>(this.base + path, body, { headers: { [CLIENT_OPERATION_HEADER]: op } }));
  }

  /** Multipart upload of one file as "file" (step photos, R4a C7). */
  upload<T>(path: string, file: File): Promise<T> {
    const fd = new FormData();
    fd.append('file', file, file.name);
    return this.call(this.http.post<T>(this.base + path, fd));
  }

  /** R5a F71: multipart upload of one file as "file" plus form fields (the label), with its own client operation id. */
  uploadWith<T>(path: string, file: File, fields: Record<string, string>, op: string): Promise<T> {
    const fd = new FormData();
    fd.append('file', file, file.name);
    for (const [k, v] of Object.entries(fields)) fd.append(k, v);
    return this.call(this.http.post<T>(this.base + path, fd, { headers: { [CLIENT_OPERATION_HEADER]: op } }));
  }

  private async call<T>(obs: Observable<T>): Promise<T> {
    try {
      return await firstValueFrom(obs);
    } catch (e) {
      if (e instanceof HttpErrorResponse) {
        const body = e.error;
        const problem = body && typeof body === 'object' && 'status' in body && 'title' in body ? (body as Problem) : null;
        throw new ApiError(e.status, problem, body, e.headers?.get('Retry-After') ?? null);
      }
      throw e;
    }
  }
}
