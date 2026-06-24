import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { ReadSpRequest, ReadSpResult } from '../models';

@Injectable({ providedIn: 'root' })
export class ReadSpService {
  private readonly baseUrl = `${environment.apiUrl}/api/read-sp`;

  constructor(private http: HttpClient) {}

  analyze(request: ReadSpRequest): Observable<ReadSpResult> {
    return this.http.post<ReadSpResult>(`${this.baseUrl}/analyze`, request);
  }
}
