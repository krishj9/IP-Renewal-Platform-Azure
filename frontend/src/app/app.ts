import { Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { DevRoleSwitcherComponent } from './core/components/dev-role-switcher.component';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, DevRoleSwitcherComponent],
  template: `
    <app-dev-role-switcher />
    <main class="shell">
      <router-outlet />
    </main>
  `,
  styles: `
    .shell {
      min-height: calc(100vh - 52px);
      background: #f8fafc;
    }
  `,
})
export class App {}
