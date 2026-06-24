import { Component, OnInit, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { SpOptimizeService } from '../../services/sp-optimize.service';
import { MissingIndexRecommendation, SpOptimizationIssue, SpOptimizeResult, SpParamMeta, SpRunResult } from '../../models';
import { environment } from '../../../environments/environment';

@Component({
  selector: 'app-sp-optimize',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './sp-optimize.html',
  styleUrl: './sp-optimize.css'
})
export class SpOptimizeComponent implements OnInit {
  connectionKeys = signal<string[]>([]);
  selectedKey    = signal('');
  spName         = signal('');

  loading        = signal(false);
  error          = signal<string | null>(null);
  result         = signal<SpOptimizeResult | null>(null);
  approach       = signal<'DMV' | 'ExecutionPlan'>('DMV');

  showDefinition = signal(false);
  expandedIndex  = signal<Set<number>>(new Set());

  // ── Run SP panel ──────────────────────────────────────────────────────────
  showRunPanel   = signal(false);
  runParams      = signal<SpParamMeta[]>([]);
  runParamValues = signal<Record<string, string>>({});
  runLoading     = signal(false);
  runError       = signal<string | null>(null);
  runSuccess     = signal<string | null>(null);

  constructor(private service: SpOptimizeService, private http: HttpClient) {}

  ngOnInit(): void {
    this.http.get<string[]>(`${environment.apiUrl}/api/database/connection-keys`).subscribe({
      next: keys => {
        this.connectionKeys.set(keys);
        if (keys.length > 0) this.selectedKey.set(keys[0]);
      }
    });
  }

  analyze(): void {
    if (!this.selectedKey() || !this.spName().trim()) return;

    this.loading.set(true);
    this.error.set(null);
    this.result.set(null);
    this.showRunPanel.set(false);
    this.runSuccess.set(null);
    this.runError.set(null);

    this.service.analyze({ connectionKey: this.selectedKey(), spName: this.spName().trim(), approach: this.approach() }).subscribe({
      next: res => {
        this.loading.set(false);
        this.result.set(res);
      },
      error: err => {
        this.loading.set(false);
        const msg = err?.error?.errorMessage ?? err?.error?.error ?? err?.message ?? 'Unknown error';
        this.error.set(msg);
      }
    });
  }

  openRunPanel(): void {
    this.runError.set(null);
    this.runSuccess.set(null);
    this.showRunPanel.set(false);
    this.runParams.set([]);
    this.runParamValues.set({});

    this.http.get<SpParamMeta[]>(
      `${environment.apiUrl}/api/sp-optimize/params`,
      { params: { connectionKey: this.selectedKey(), spName: this.spName().trim() } }
    ).subscribe({
      next: params => {
        const vals: Record<string, string> = {};
        for (const p of params) vals[p.name] = '';
        this.runParams.set(params);
        this.runParamValues.set(vals);
        this.showRunPanel.set(true);
      },
      error: err => {
        const msg = err?.error?.error ?? err?.message ?? 'Failed to load parameters';
        this.runError.set(msg);
      }
    });
  }

  setParamValue(name: string, value: string): void {
    this.runParamValues.set({ ...this.runParamValues(), [name]: value });
  }

  runSp(): void {
    const missing = this.runParams()
      .filter(p => !p.hasDefault && !p.isOutput)
      .filter(p => {
        const v = this.runParamValues()[p.name] ?? '';
        return v.trim() === '';
      })
      .map(p => p.name);

    if (missing.length > 0) {
      this.runError.set(`Required parameter(s) not filled: ${missing.join(', ')}`);
      return;
    }

    this.runLoading.set(true);
    this.runError.set(null);
    this.runSuccess.set(null);

    const parameters: Record<string, string | null> = {};
    for (const [k, v] of Object.entries(this.runParamValues())) {
      parameters[k] = v.trim() === '' ? null : v.trim();
    }

    this.http.post<SpRunResult>(`${environment.apiUrl}/api/sp-optimize/run`, {
      connectionKey: this.selectedKey(),
      spName: this.spName().trim(),
      parameters
    }).subscribe({
      next: res => {
        this.runLoading.set(false);
        this.runSuccess.set(res.message ?? 'SP executed successfully.');
        this.showRunPanel.set(false);
        this.analyze();
      },
      error: err => {
        this.runLoading.set(false);
        const msg = err?.error?.errorMessage ?? err?.error?.error ?? err?.message ?? 'Execution failed';
        this.runError.set(msg);
      }
    });
  }

  cancelRun(): void {
    this.showRunPanel.set(false);
    this.runError.set(null);
  }

  toggleIssue(i: number): void {
    const s = new Set(this.expandedIndex());
    s.has(i) ? s.delete(i) : s.add(i);
    this.expandedIndex.set(s);
  }

  severityColor(s: string): string {
    return ({ High: '#e53935', Medium: '#fb8c00', Low: '#fdd835', Info: '#42a5f5' })[s] ?? '#999';
  }

  severityBg(s: string): string {
    return ({ High: '#fdecea', Medium: '#fff3e0', Low: '#fffde7', Info: '#e3f2fd' })[s] ?? '#f5f5f5';
  }

  scoreColor(score: number): string {
    if (score >= 80) return '#2e7d32';
    if (score >= 50) return '#ef6c00';
    return '#c62828';
  }

  trackByIndex(i: number): number { return i; }
}
