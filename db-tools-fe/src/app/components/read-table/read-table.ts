import { Component, OnInit, signal, HostListener } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { ReadTableService } from '../../services/read-table.service';
import { ReadTableResult, TableForeignKeyInfo } from '../../models';
import { environment } from '../../../environments/environment';
import { Network, DataSet } from 'vis-network/standalone';

@Component({
  selector: 'app-read-table',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './read-table.html',
  styleUrl: './read-table.css'
})
export class ReadTableComponent implements OnInit {
  connectionKeys = signal<string[]>([]);
  selectedKey    = signal('');
  tableName      = signal('');

  loading = signal(false);
  error   = signal<string | null>(null);
  result  = signal<ReadTableResult | null>(null);

  showRelations   = signal(false);
  expandedTrigger = signal<Set<number>>(new Set());
  copiedTrigger   = signal<number | null>(null);

  suggestions     = signal<string[]>([]);
  showSuggestions = signal(false);
  private _debounceTimer: ReturnType<typeof setTimeout> | null = null;

  showErd       = signal(false);
  erdLoading    = signal(false);
  erdError      = signal<string | null>(null);
  erdFullscreen = signal(false);
  private _erdNetwork: any = null;

  constructor(private service: ReadTableService, private http: HttpClient) {}

  ngOnInit(): void {
    this.http.get<string[]>(`${environment.apiUrl}/api/database/connection-keys`).subscribe({
      next: keys => {
        this.connectionKeys.set(keys);
        if (keys.length > 0) this.selectedKey.set(keys[0]);
      }
    });
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(e: MouseEvent): void {
    const target = e.target as HTMLElement;
    if (!target.closest('.suggestion-wrapper')) {
      this.showSuggestions.set(false);
    }
  }

  onTableNameInput(value: string): void {
    this.tableName.set(value);
    if (this._debounceTimer) clearTimeout(this._debounceTimer);
    const trimmed = value.trim().replace(/^\[|\]$/g, '');
    if (trimmed.length < 3) { this.suggestions.set([]); this.showSuggestions.set(false); return; }

    this._debounceTimer = setTimeout(() => {
      const searchTerm = trimmed.includes('].') ? trimmed.split('].').pop()!.replace(/^\[|\]$/g, '') : trimmed;
      this.http.get<string[]>(
        `${environment.apiUrl}/api/read-table/suggestions`,
        { params: { connectionKey: this.selectedKey(), search: searchTerm } }
      ).subscribe({
        next: items => { this.suggestions.set(items); this.showSuggestions.set(items.length > 0); },
        error: () => { this.suggestions.set([]); this.showSuggestions.set(false); }
      });
    }, 300);
  }

  selectSuggestion(s: string): void {
    this.tableName.set(s);
    this.suggestions.set([]);
    this.showSuggestions.set(false);
  }

  analyze(): void {
    if (!this.selectedKey() || !this.tableName().trim()) return;
    this.showSuggestions.set(false);
    this.loading.set(true);
    this.error.set(null);
    this.result.set(null);
    this.showRelations.set(false);
    this.showErd.set(false);
    this.erdError.set(null);
    this._erdNetwork?.destroy();
    this._erdNetwork = null;

    this.service.analyze({ connectionKey: this.selectedKey(), tableName: this.tableName().trim() }).subscribe({
      next: res => { this.loading.set(false); this.result.set(res); },
      error: err => {
        this.loading.set(false);
        this.error.set(err?.error?.errorMessage ?? err?.error?.error ?? err?.message ?? 'Unknown error');
      }
    });
  }

  toggleTrigger(i: number): void {
    const s = new Set(this.expandedTrigger());
    s.has(i) ? s.delete(i) : s.add(i);
    this.expandedTrigger.set(s);
  }

  copyTrigger(text: string, i: number): void {
    navigator.clipboard.writeText(text ?? '').then(() => {
      this.copiedTrigger.set(i);
      setTimeout(() => this.copiedTrigger.set(null), 2000);
    });
  }

  fksOf(fks: TableForeignKeyInfo[], direction: string): TableForeignKeyInfo[] {
    return fks.filter(f => f.direction === direction);
  }

  toggleErd(result: ReadTableResult): void {
    if (this.showErd()) {
      this._erdNetwork?.destroy();
      this._erdNetwork = null;
      if (document.fullscreenElement) document.exitFullscreen();
      this.showErd.set(false);
      return;
    }
    this.showErd.set(true);
    this.erdLoading.set(true);
    this.erdError.set(null);
    setTimeout(() => {
      try {
        const container = document.getElementById('erd-container');
        if (!container) throw new Error('ERD container element not found.');
        const { nodes, edges } = this.buildErdData(result.foreignKeys, result.tableName, result.schemaName);
        this._erdNetwork = new Network(
          container,
          { nodes: new DataSet(nodes), edges: new DataSet(edges) },
          {
            nodes: {
              shape: 'box', margin: { top: 12, right: 12, bottom: 12, left: 12 },
              font: { size: 14, face: 'monospace' },
              borderWidth: 2,
              color: { background: '#f8fafc', border: '#94a3b8', highlight: { background: '#f1f5f9', border: '#475569' } },
              shadow: true
            },
            edges: {
              arrows: { to: { enabled: true, scaleFactor: 0.8 } },
              smooth: { enabled: true, type: 'curvedCW', roundness: 0.2 },
              color: { color: '#94a3b8', highlight: '#7c3aed' },
              font: { size: 11, align: 'middle', color: '#64748b', strokeWidth: 3, strokeColor: '#fff' },
              width: 2
            },
            physics: {
              enabled: true,
              solver: 'barnesHut',
              barnesHut: { gravitationalConstant: -5000, springLength: 200 },
              stabilization: { iterations: 300, fit: true }
            },
            interaction: { dragNodes: true, dragView: true, zoomView: true, hover: true },
            layout: { randomSeed: 42 }
          }
        );
        this._erdNetwork.once('stabilizationIterationsDone', () => {
          this._erdNetwork.setOptions({ physics: { enabled: false } });
        });
      } catch (e: any) {
        this.erdError.set(e?.message ?? 'Failed to render ERD');
        this.showErd.set(false);
      } finally {
        this.erdLoading.set(false);
      }
    }, 50);
  }

  toggleErdFullscreen(): void {
    const el = document.getElementById('erd-panel-wrap');
    if (!el) return;
    if (!document.fullscreenElement) {
      el.requestFullscreen().catch(() => {});
    } else {
      document.exitFullscreen();
    }
  }

  @HostListener('document:fullscreenchange')
  onFullscreenChange(): void {
    const isFs = !!document.fullscreenElement;
    this.erdFullscreen.set(isFs);
    // Give the browser one frame to finish the fullscreen layout transition,
    // then set an explicit pixel height so vis-network can measure the container.
    requestAnimationFrame(() => {
      const netEl = document.getElementById('erd-container');
      if (netEl) {
        netEl.style.height = isFs ? `${window.innerHeight - 44}px` : '';
      }
      requestAnimationFrame(() => {
        this._erdNetwork?.redraw();
        this._erdNetwork?.fit();
      });
    });
  }

  private buildErdData(fks: TableForeignKeyInfo[], tableName: string, schemaName: string) {
    const nodes: any[] = [];
    const edges: any[] = [];
    const nodeSet = new Set<string>();
    const curId = `[${schemaName}].[${tableName}]`;
    nodeSet.add(curId);
    nodes.push({
      id: curId, label: `${schemaName}\n${tableName}`,
      color: { background: '#ede9fe', border: '#7c3aed', highlight: { background: '#ddd6fe', border: '#5b21b6' } },
      font: { bold: true, color: '#4c1d95', size: 14, face: 'monospace' }
    });
    for (const fk of fks) {
      if (fk.direction === 'OUTBOUND') {
        const tid = `[${fk.toSchema}].[${fk.toTable}]`;
        if (!nodeSet.has(tid)) { nodeSet.add(tid); nodes.push({ id: tid, label: `${fk.toSchema}\n${fk.toTable}` }); }
        edges.push({ from: curId, to: tid, label: fk.name, title: fk.name });
      } else {
        const sid = `[${fk.fromSchema}].[${fk.fromTable}]`;
        if (!nodeSet.has(sid)) { nodeSet.add(sid); nodes.push({ id: sid, label: `${fk.fromSchema}\n${fk.fromTable}` }); }
        edges.push({ from: sid, to: curId, label: fk.name, title: fk.name });
      }
    }
    return { nodes, edges };
  }

  friendlyType(typeDesc: string): string {
    const map: Record<string, string> = {
      USER_TABLE:                       'Table',
      VIEW:                             'View',
      SQL_STORED_PROCEDURE:             'Stored Procedure',
      SQL_SCALAR_FUNCTION:              'Scalar Function',
      SQL_TABLE_VALUED_FUNCTION:        'Table Function',
      SQL_INLINE_TABLE_VALUED_FUNCTION: 'Inline Function',
      AGGREGATE_FUNCTION:               'Aggregate Function',
      SYNONYM:                          'Synonym',
    };
    return map[typeDesc] ?? typeDesc.replace(/_/g, ' ').replace(/\b\w/g, c => c.toUpperCase());
  }

  typeColor(typeDesc: string): string {
    if (typeDesc === 'USER_TABLE')           return '#1565c0';
    if (typeDesc === 'VIEW')                 return '#6a1b9a';
    if (typeDesc.includes('FUNCTION'))       return '#2e7d32';
    if (typeDesc === 'SQL_STORED_PROCEDURE') return '#e65100';
    if (typeDesc === 'SYNONYM')              return '#00838f';
    return '#555';
  }

  typeBg(typeDesc: string): string {
    if (typeDesc === 'USER_TABLE')           return '#e3f2fd';
    if (typeDesc === 'VIEW')                 return '#f3e5f5';
    if (typeDesc.includes('FUNCTION'))       return '#e8f5e9';
    if (typeDesc === 'SQL_STORED_PROCEDURE') return '#fff3e0';
    if (typeDesc === 'SYNONYM')              return '#e0f7fa';
    return '#f5f5f5';
  }

  trackByIndex(i: number): number { return i; }
}
