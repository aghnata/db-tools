import { Component, OnInit, signal, HostListener } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { ReadSpService } from '../../services/read-sp.service';
import { ReadSpResult, SpRelatedObject, SpTableInfo, SpJoinRelationship } from '../../models';
import { environment } from '../../../environments/environment';
import { Network, DataSet } from 'vis-network/standalone';

@Component({
  selector: 'app-read-sp',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './read-sp.html',
  styleUrl: './read-sp.css'
})
export class ReadSpComponent implements OnInit {
  connectionKeys = signal<string[]>([]);
  selectedKey    = signal('');
  spName         = signal('');

  loading        = signal(false);
  error          = signal<string | null>(null);
  result         = signal<ReadSpResult | null>(null);

  showDefinition = signal(false);
  expandedCte    = signal<Set<number>>(new Set());
  activeOp       = signal<string | null>(null);
  copiedDef      = signal(false);
  showRelations  = signal(false);

  showErd       = signal(false);
  erdLoading    = signal(false);
  erdError      = signal<string | null>(null);
  erdFullscreen = signal(false);
  private _erdNetwork: any = null;

  constructor(private service: ReadSpService, private http: HttpClient) {}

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
    this.showErd.set(false);
    this.erdError.set(null);
    this._erdNetwork?.destroy();
    this._erdNetwork = null;

    this.service.analyze({ connectionKey: this.selectedKey(), spName: this.spName().trim() }).subscribe({
      next: res => { this.loading.set(false); this.result.set(res); this.activeOp.set(null); },
      error: err => {
        this.loading.set(false);
        this.error.set(err?.error?.errorMessage ?? err?.error?.error ?? err?.message ?? 'Unknown error');
      }
    });
  }

  toggleCte(i: number): void {
    const s = new Set(this.expandedCte());
    s.has(i) ? s.delete(i) : s.add(i);
    this.expandedCte.set(s);
  }

  toggleOp(op: string): void {
    this.activeOp.set(this.activeOp() === op ? null : op);
  }

  snippetsFor(op: string): string[] {
    return this.result()?.operationSnippets.find(s => s.operation === op)?.snippets ?? [];
  }

  operationColor(op: string): string {
    return ({ SELECT: '#1565c0', INSERT: '#2e7d32', UPDATE: '#e65100', DELETE: '#b71c1c', MERGE: '#6a1b9a' })[op] ?? '#555';
  }

  operationBg(op: string): string {
    return ({ SELECT: '#e3f2fd', INSERT: '#e8f5e9', UPDATE: '#fff3e0', DELETE: '#ffebee', MERGE: '#f3e5f5' })[op] ?? '#f5f5f5';
  }

  joinColor(j: string): string {
    if (j.includes('LEFT'))  return '#e65100';
    if (j.includes('RIGHT')) return '#1565c0';
    if (j.includes('FULL'))  return '#6a1b9a';
    if (j.includes('CROSS')) return '#b71c1c';
    return '#2e7d32'; // INNER
  }

  refsOf(objects: SpRelatedObject[], direction: string): SpRelatedObject[] {
    return objects.filter(o => o.direction === direction);
  }

  friendlyType(typeDesc: string): string {
    const map: Record<string, string> = {
      USER_TABLE:                          'Table',
      VIEW:                                'View',
      SQL_STORED_PROCEDURE:                'Stored Procedure',
      SQL_SCALAR_FUNCTION:                 'Scalar Function',
      SQL_TABLE_VALUED_FUNCTION:           'Table Function',
      SQL_INLINE_TABLE_VALUED_FUNCTION:    'Inline Function',
      AGGREGATE_FUNCTION:                  'Aggregate Function',
      SYNONYM:                             'Synonym',
      UNRESOLVED:                          'Unresolved',
    };
    return map[typeDesc] ?? typeDesc.replace(/_/g, ' ').replace(/\b\w/g, c => c.toUpperCase());
  }

  typeColor(typeDesc: string): string {
    if (typeDesc === 'USER_TABLE')              return '#1565c0';
    if (typeDesc === 'VIEW')                    return '#6a1b9a';
    if (typeDesc.includes('FUNCTION'))          return '#2e7d32';
    if (typeDesc === 'SQL_STORED_PROCEDURE')    return '#e65100';
    if (typeDesc === 'SYNONYM')                 return '#00838f';
    return '#555';
  }

  typeBg(typeDesc: string): string {
    if (typeDesc === 'USER_TABLE')              return '#e3f2fd';
    if (typeDesc === 'VIEW')                    return '#f3e5f5';
    if (typeDesc.includes('FUNCTION'))          return '#e8f5e9';
    if (typeDesc === 'SQL_STORED_PROCEDURE')    return '#fff3e0';
    if (typeDesc === 'SYNONYM')                 return '#e0f7fa';
    return '#f5f5f5';
  }

  copyDefinition(text: string): void {
    navigator.clipboard.writeText(text).then(() => {
      this.copiedDef.set(true);
      setTimeout(() => this.copiedDef.set(false), 2000);
    });
  }

  trackByIndex(i: number): number { return i; }

  /** Returns 'Schema.Table' when schema is known, otherwise just 'Table'. */
  qualifyTable(tableName: string): string {
    const t = this.result()?.tables.find(x => x.name === tableName);
    return t?.schemaName ? `${t.schemaName}.${tableName}` : tableName;
  }

  toggleErd(result: ReadSpResult): void {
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
        const container = document.getElementById('sp-erd-container');
        if (!container) throw new Error('ERD container element not found.');
        const { nodes, edges } = this.buildErdData(result.tables, result.relationships);
        if (nodes.length === 0) throw new Error('No tables found. Ensure the SP references tables.');
        this._erdNetwork = new Network(
          container,
          { nodes: new DataSet(nodes), edges: new DataSet(edges) },
          {
            nodes: {
              shape: 'box',
              margin: { top: 12, right: 12, bottom: 12, left: 12 },
              font: { size: 13, face: 'monospace' },
              borderWidth: 2,
              shadow: true
            },
            edges: {
              arrows: { to: { enabled: true, scaleFactor: 0.8 } },
              smooth: { enabled: true, type: 'curvedCW', roundness: 0.2 },
              font: { size: 10, align: 'middle', color: '#555', strokeWidth: 3, strokeColor: '#fff' },
              width: 2
            },
            physics: {
              enabled: true, solver: 'barnesHut',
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

  private buildErdData(tables: SpTableInfo[], relationships: SpJoinRelationship[]) {
    const nodes: any[] = [];
    const edges: any[] = [];
    const nodeSet = new Set<string>();

    const nodeColor = (joinType: string) => {
      if (joinType === 'FROM') return { background: '#ede9fe', border: '#7c3aed', highlight: { background: '#ddd6fe', border: '#5b21b6' } };
      if (joinType.includes('LEFT'))  return { background: '#fff7ed', border: '#c2410c', highlight: { background: '#fed7aa', border: '#9a3412' } };
      if (joinType.includes('RIGHT')) return { background: '#eff6ff', border: '#1d4ed8', highlight: { background: '#bfdbfe', border: '#1e3a8a' } };
      if (joinType.includes('FULL'))  return { background: '#faf5ff', border: '#7e22ce' };
      return { background: '#f0fdf4', border: '#166534', highlight: { background: '#bbf7d0', border: '#14532d' } };
    };

    for (const t of tables) {
      if (!nodeSet.has(t.name)) {
        nodeSet.add(t.name);
        const ops = t.operations.join(', ') || '—';
        nodes.push({
          id: t.name,
          label: (() => {
            const qn = t.schemaName ? `${t.schemaName}.${t.name}` : t.name;
            return t.aliases.length ? `${qn}\n(aliases: ${t.aliases.join(', ')})` : qn;
          })(),
          title: `Join: ${t.joinType}  |  Ops: ${ops}`,
          color: nodeColor(t.joinType),
          font: { size: 13, face: 'monospace', bold: t.joinType === 'FROM' },
          shape: 'box',
          margin: { top: 12, right: 12, bottom: 12, left: 12 },
          borderWidth: 2,
          shadow: true
        });
      }
    }

    const edgeColor = (jt: string) => {
      if (jt.includes('LEFT'))  return '#c2410c';
      if (jt.includes('RIGHT')) return '#1d4ed8';
      if (jt.includes('FULL'))  return '#7e22ce';
      if (jt.includes('CROSS')) return '#b91c1c';
      return '#166534';
    };

    for (const rel of relationships) {
      for (const side of [rel.leftTable, rel.rightTable]) {
        if (!nodeSet.has(side)) {
          nodeSet.add(side);
          nodes.push({ id: side, label: side, shape: 'box', margin: { top: 12, right: 12, bottom: 12, left: 12 }, borderWidth: 2, shadow: true, font: { size: 13, face: 'monospace' } });
        }
      }
      edges.push({
        from: rel.leftTable, to: rel.rightTable,
        label: rel.joinType,
        title: `ON ${rel.condition}`,
        color: { color: edgeColor(rel.joinType), highlight: edgeColor(rel.joinType) },
        font: { size: 10, align: 'middle', color: '#374151', strokeWidth: 3, strokeColor: '#fff' }
      });
    }

    if (edges.length === 0 && nodes.length > 1) {
      const fromNode = tables.find(t => t.joinType === 'FROM');
      if (fromNode) {
        for (const t of tables) {
          if (t.name !== fromNode.name) {
            const col = edgeColor(t.joinType);
            edges.push({
              from: fromNode.name, to: t.name,
              label: t.joinType,
              color: { color: col, highlight: col },
              font: { size: 10, align: 'middle', color: '#374151', strokeWidth: 3, strokeColor: '#fff' }
            });
          }
        }
      }
    }

    return { nodes, edges };
  }

  toggleErdFullscreen(): void {
    const el = document.getElementById('sp-erd-panel-wrap');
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
    requestAnimationFrame(() => {
      const netEl = document.getElementById('sp-erd-container');
      if (netEl) netEl.style.height = isFs ? `${window.innerHeight - 44}px` : '';
      requestAnimationFrame(() => { this._erdNetwork?.redraw(); this._erdNetwork?.fit(); });
    });
  }
}
