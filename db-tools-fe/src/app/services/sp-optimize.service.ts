import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { SpOptimizeRequest, SpOptimizeResult } from '../models';

@Injectable({ providedIn: 'root' })
export class SpOptimizeService {
  private readonly baseUrl = `${environment.apiUrl}/api/sp-optimize`;

  constructor(private http: HttpClient) {}

  analyze(request: SpOptimizeRequest): Observable<SpOptimizeResult> {
    return this.http.post<SpOptimizeResult>(`${this.baseUrl}/analyze`, request);
  }
}
