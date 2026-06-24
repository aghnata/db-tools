import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { ReadTableRequest, ReadTableResult } from '../models';

@Injectable({ providedIn: 'root' })
export class ReadTableService {
  private readonly baseUrl = `${environment.apiUrl}/api/read-table`;

  constructor(private http: HttpClient) {}

  analyze(request: ReadTableRequest): Observable<ReadTableResult> {
    return this.http.post<ReadTableResult>(`${this.baseUrl}/analyze`, request);
  }
}
