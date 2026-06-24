import { Routes } from '@angular/router';
import { LayoutComponent } from './components/layout/layout';
import { ReadTableComponent } from './components/read-table/read-table';
import { ReadSpComponent } from './components/read-sp/read-sp';
import { SpOptimizeComponent } from './components/sp-optimize/sp-optimize';

export const routes: Routes = [
  {
    path: '',
    component: LayoutComponent,
    children: [
      { path: 'read-sp', component: ReadSpComponent },
      { path: 'read-table', component: ReadTableComponent },
      { path: 'sp-optimize', component: SpOptimizeComponent },
      { path: '', redirectTo: 'read-table', pathMatch: 'full' },
    ]
  }
];
