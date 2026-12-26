import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { FormField, form, maxLength, pattern, required, submit } from '@angular/forms/signals';
import { firstValueFrom } from 'rxjs';
import {
  AssetType,
  DocumentAttachmentDto,
  IpAssetDto,
} from '../../core/models/docketing.models';
import { ProblemDetailsError } from '../../core/models/tenancy.models';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { SessionContextService } from '../../core/services/session-context.service';

interface AddAssetFormModel {
  assetType: AssetType;
  jurisdictionCode: string;
  title: string;
  officialNumber: string;
  grantDate: string;
  filingDate: string;
}

@Component({
  selector: 'app-portfolio-page',
  standalone: true,
  imports: [FormField],
  template: `
    <div class="page">
      <header class="page-header">
        <div>
          <p class="eyebrow">BR-02 &middot; BR-09 &middot; Portfolio &amp; Docketing</p>
          <h1>IP Portfolio, Deadlines &amp; Grant PDFs</h1>
          <p class="subtitle">
            Track patents and trademarks, attach official Grant PDFs to Blob Storage, and verify deterministically calculated renewal deadlines.
          </p>
        </div>

        <div class="header-actions">
          <div class="stat-card">
            <span class="stat-label">Assets</span>
            <strong class="stat-value">{{ assets().length }}</strong>
          </div>
          <div class="stat-card">
            <span class="stat-label">Unverified Deadlines</span>
            <strong class="stat-value warn">{{ unverifiedCount() }}</strong>
          </div>
          <button
            type="button"
            class="btn-secondary"
            (click)="loadAssets()"
            [disabled]="loading() || !hasTenant()"
          >
            {{ loading() ? 'Refreshing...' : 'Refresh' }}
          </button>
        </div>
      </header>

      @if (!hasTenant()) {
        <div class="notice warn">
          No <strong>X-Tenant-Id</strong> is set. Onboard a tenant on <strong>Onboarding</strong> or paste a Tenant UUID into the dev bar above.
        </div>
      }

      @if (errorMessage()) {
        <div class="notice error-banner" role="alert">{{ errorMessage() }}</div>
      }

      @if (successMessage()) {
        <div class="notice ok-banner" role="status">{{ successMessage() }}</div>
      }

      <div class="grid">
        <section class="card" aria-labelledby="add-asset-heading">
          <div class="card-header">
            <h2 id="add-asset-heading">Add IP Asset</h2>
            <span class="role-chip" [class.ok]="isIpManager()">
              Requires: IP_MANAGER
            </span>
          </div>

          @if (!isIpManager()) {
            <div class="notice warn">
              Current role is <strong>{{ session.role() }}</strong>. Switch to <strong>IP_MANAGER</strong> to add assets or verify deadlines.
            </div>
          }

          <form (submit)="onSubmitAsset($event)" novalidate class="form-grid">
            <label class="form-field">
              <span>Asset Type</span>
              <select [formField]="assetForm.assetType">
                <option value="PATENT">Patent</option>
                <option value="TRADEMARK">Trademark</option>
              </select>
            </label>

            <label class="form-field">
              <span>Jurisdiction (2-Letter)</span>
              <input
                type="text"
                [formField]="assetForm.jurisdictionCode"
                placeholder="US, EP, JP"
              />
              @if (assetForm.jurisdictionCode().touched() && assetForm.jurisdictionCode().invalid()) {
                <small class="error">Enter a 2-letter code (e.g., US, EP, JP).</small>
              }
            </label>

            <label class="form-field span-2">
              <span>Title / Mark Name</span>
              <input
                type="text"
                [formField]="assetForm.title"
                placeholder="Autonomous Navigation Actuator"
              />
              @if (assetForm.title().touched() && assetForm.title().invalid()) {
                <small class="error">Title is required (max 250 characters).</small>
              }
            </label>

            <label class="form-field span-2">
              <span>Official Patent / Registration Number</span>
              <input
                type="text"
                [formField]="assetForm.officialNumber"
                placeholder="US12345678B2"
              />
              @if (assetForm.officialNumber().touched() && assetForm.officialNumber().invalid()) {
                <small class="error">Official number is required.</small>
              }
            </label>

            <label class="form-field">
              <span>Grant / Registration Date</span>
              <input type="date" [formField]="assetForm.grantDate" />
              @if (assetForm.grantDate().touched() && assetForm.grantDate().invalid()) {
                <small class="error">Grant date is required.</small>
              }
            </label>

            <label class="form-field">
              <span>Filing Date (Optional — EP anchor)</span>
              <input type="date" [formField]="assetForm.filingDate" />
            </label>

            <label class="form-field span-2">
              <span>Grant Certificate PDF (Optional)</span>
              <input
                #fileInput
                type="file"
                accept="application/pdf,.pdf"
                (change)="onFileSelected($event)"
              />
              @if (selectedFile()) {
                <small class="hint">
                  Attached: <strong>{{ selectedFile()!.name }}</strong>
                  ({{ formatBytes(selectedFile()!.size) }})
                </small>
              }
              @if (fileError()) {
                <small class="error">{{ fileError() }}</small>
              }
            </label>

            <div class="form-actions span-2">
              <button
                type="submit"
                class="btn-primary"
                [disabled]="submitting() || !hasTenant() || !isIpManager()"
                (click)="captureFileInput(fileInput)"
              >
                {{ submitting() ? 'Creating Asset...' : 'Create Asset & Calculate Deadlines' }}
              </button>
            </div>
          </form>
        </section>

        <section class="card" aria-labelledby="portfolio-heading">
          <div class="card-header">
            <h2 id="portfolio-heading">Portfolio Assets &amp; Deadlines</h2>
            <span class="pill">{{ assets().length }} total</span>
          </div>

          @if (assets().length === 0 && !loading()) {
            <div class="empty-state">
              <p>No assets in this tenant portfolio yet.</p>
              <small>Create a US Patent, EP Patent, or Trademark to generate deterministic renewal deadlines.</small>
            </div>
          }

          <div class="asset-list">
            @for (asset of assets(); track asset.id) {
              <article class="asset-card">
                <div class="asset-top">
                  <div>
                    <div class="asset-badges">
                      <span class="badge-type">{{ asset.assetType }}</span>
                      <span class="badge-jur">{{ asset.jurisdictionCode }}</span>
                      <code class="official-no">{{ asset.officialNumber }}</code>
                    </div>
                    <h3>{{ asset.title }}</h3>
                    <p class="asset-meta">
                      Grant Date: <strong>{{ asset.grantDate }}</strong>
                      @if (asset.filingDate) {
                        &middot; Filing Date: <strong>{{ asset.filingDate }}</strong>
                      }
                    </p>
                  </div>

                  <div class="asset-docs">
                    @for (doc of asset.documents; track doc.id) {
                      <button
                        type="button"
                        class="btn-doc"
                        (click)="downloadPdf(doc)"
                        [title]="'SHA-256: ' + doc.sha256Hash"
                      >
                        Download {{ doc.fileName }}
                      </button>
                    }
                    @if (asset.documents.length === 0) {
                      <span class="muted">No Grant PDF</span>
                    }
                  </div>
                </div>

                <div class="table-wrap">
                  <table class="deadline-table">
                    <thead>
                      <tr>
                        <th>Window</th>
                        <th>Due Date</th>
                        <th>Grace End</th>
                        <th>Rule</th>
                        <th>Status</th>
                        <th>Action</th>
                      </tr>
                    </thead>
                    <tbody>
                      @for (ev of asset.docketEvents; track ev.id) {
                        <tr>
                          <td><strong>{{ ev.windowLabel }}</strong></td>
                          <td>
                            {{ ev.dueDate }}
                            @if (ev.rawDueDate !== ev.dueDate) {
                              <small class="rollover" [title]="'Weekend rollover from ' + ev.rawDueDate">
                                (raw {{ ev.rawDueDate }})
                              </small>
                            }
                          </td>
                          <td>{{ ev.graceEndDate }}</td>
                          <td><code>{{ ev.ruleVersion }}</code></td>
                          <td>
                            <span
                              class="status-badge"
                              [class.verified]="ev.verificationStatus === 'VERIFIED'"
                            >
                              {{ ev.verificationStatus }}
                            </span>
                          </td>
                          <td>
                            @if (ev.verificationStatus === 'UNVERIFIED' && isIpManager()) {
                              <button
                                type="button"
                                class="btn-verify"
                                (click)="verifyEvent(ev.id)"
                                [disabled]="verifyingId() === ev.id"
                              >
                                {{ verifyingId() === ev.id ? 'Verifying...' : 'Verify Deadline' }}
                              </button>
                            } @else if (ev.verificationStatus === 'VERIFIED') {
                              <small class="verified-meta">by {{ ev.verifiedByActorId }}</small>
                            } @else {
                              <small class="muted">IP_MANAGER only</small>
                            }
                          </td>
                        </tr>
                      }
                    </tbody>
                  </table>
                </div>
              </article>
            }
          </div>
        </section>
      </div>
    </div>
  `,
  styles: `
    .page {
      max-width: 1280px;
      margin: 0 auto;
      padding: 1.5rem 1.25rem 3rem;
      display: flex;
      flex-direction: column;
      gap: 1.25rem;
    }

    .page-header {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: flex-start;
      gap: 1rem;
    }

    .eyebrow {
      margin: 0 0 0.25rem;
      font-size: 0.75rem;
      font-weight: 700;
      letter-spacing: 0.06em;
      text-transform: uppercase;
      color: #0284c7;
    }

    h1 {
      margin: 0;
      font-size: 1.65rem;
      color: #0f172a;
    }

    .subtitle {
      margin: 0.35rem 0 0;
      color: #475569;
      max-width: 680px;
      font-size: 0.92rem;
    }

    .header-actions {
      display: flex;
      align-items: center;
      gap: 0.75rem;
    }

    .stat-card {
      background: #ffffff;
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.5rem 0.9rem;
      display: flex;
      flex-direction: column;
      align-items: center;
      min-width: 90px;
    }

    .stat-label {
      font-size: 0.7rem;
      color: #64748b;
      text-transform: uppercase;
      font-weight: 600;
    }

    .stat-value {
      font-size: 1.25rem;
      color: #0f172a;
    }

    .stat-value.warn {
      color: #b45309;
    }

    .grid {
      display: grid;
      grid-template-columns: minmax(320px, 420px) 1fr;
      gap: 1.25rem;
      align-items: start;
    }

    @media (max-width: 980px) {
      .grid {
        grid-template-columns: 1fr;
      }
    }

    .card {
      background: #ffffff;
      border: 1px solid #e2e8f0;
      border-radius: 10px;
      padding: 1.25rem;
      box-shadow: 0 1px 2px rgba(15, 23, 42, 0.04);
    }

    .card-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: 1rem;
      gap: 0.5rem;
    }

    .card-header h2 {
      margin: 0;
      font-size: 1.05rem;
      color: #0f172a;
    }

    .role-chip,
    .pill {
      font-size: 0.7rem;
      font-weight: 700;
      padding: 0.2rem 0.55rem;
      border-radius: 999px;
      background: #f1f5f9;
      color: #475569;
    }

    .role-chip.ok {
      background: #dcfce7;
      color: #166534;
    }

    .notice {
      padding: 0.7rem 0.9rem;
      border-radius: 6px;
      font-size: 0.85rem;
      margin-bottom: 0.75rem;
    }

    .notice.warn {
      background: #fef3c7;
      color: #92400e;
      border: 1px solid #fcd34d;
    }

    .notice.error-banner {
      background: #fee2e2;
      color: #991b1b;
      border: 1px solid #fca5a5;
    }

    .notice.ok-banner {
      background: #dcfce7;
      color: #166534;
      border: 1px solid #86efac;
    }

    .form-grid {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 0.85rem;
    }

    .form-field {
      display: flex;
      flex-direction: column;
      gap: 0.3rem;
      font-size: 0.82rem;
    }

    .form-field span {
      font-weight: 600;
      color: #334155;
    }

    .form-field input,
    .form-field select {
      border: 1px solid #cbd5e1;
      border-radius: 6px;
      padding: 0.48rem 0.6rem;
      font-size: 0.85rem;
      font-family: inherit;
    }

    .span-2 {
      grid-column: span 2;
    }

    .error {
      color: #b91c1c;
      font-size: 0.75rem;
    }

    .hint {
      color: #475569;
      font-size: 0.75rem;
    }

    .form-actions {
      margin-top: 0.25rem;
    }

    button {
      cursor: pointer;
      font-family: inherit;
      font-weight: 600;
      border-radius: 6px;
      transition: background 0.15s ease;
    }

    button:disabled {
      opacity: 0.55;
      cursor: not-allowed;
    }

    .btn-primary {
      width: 100%;
      background: #0284c7;
      color: #ffffff;
      border: none;
      padding: 0.62rem 1rem;
      font-size: 0.88rem;
    }

    .btn-primary:hover:not(:disabled) {
      background: #0369a1;
    }

    .btn-secondary {
      background: #ffffff;
      border: 1px solid #cbd5e1;
      color: #0f172a;
      padding: 0.5rem 0.9rem;
      font-size: 0.82rem;
    }

    .btn-verify {
      background: #0f766e;
      color: #ffffff;
      border: none;
      padding: 0.32rem 0.65rem;
      font-size: 0.74rem;
    }

    .btn-verify:hover:not(:disabled) {
      background: #115e59;
    }

    .btn-doc {
      background: #eff6ff;
      color: #1d4ed8;
      border: 1px solid #bfdbfe;
      padding: 0.35rem 0.65rem;
      font-size: 0.75rem;
    }

    .empty-state {
      text-align: center;
      padding: 2rem 1rem;
      color: #64748b;
      border: 1px dashed #cbd5e1;
      border-radius: 8px;
    }

    .asset-list {
      display: flex;
      flex-direction: column;
      gap: 1rem;
    }

    .asset-card {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 1rem;
      background: #f8fafc;
    }

    .asset-top {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      gap: 0.75rem;
      margin-bottom: 0.75rem;
    }

    .asset-badges {
      display: flex;
      align-items: center;
      gap: 0.4rem;
      margin-bottom: 0.3rem;
    }

    .badge-type,
    .badge-jur {
      font-size: 0.68rem;
      font-weight: 700;
      padding: 0.15rem 0.45rem;
      border-radius: 4px;
    }

    .badge-type {
      background: #e0f2fe;
      color: #0369a1;
    }

    .badge-jur {
      background: #ede9fe;
      color: #5b21b6;
    }

    .official-no {
      font-size: 0.78rem;
      color: #334155;
    }

    .asset-card h3 {
      margin: 0;
      font-size: 1rem;
      color: #0f172a;
    }

    .asset-meta {
      margin: 0.25rem 0 0;
      font-size: 0.8rem;
      color: #475569;
    }

    .asset-docs {
      display: flex;
      flex-direction: column;
      align-items: flex-end;
      gap: 0.35rem;
    }

    .table-wrap {
      overflow-x: auto;
    }

    .deadline-table {
      width: 100%;
      border-collapse: collapse;
      font-size: 0.8rem;
      background: #ffffff;
      border-radius: 6px;
      overflow: hidden;
    }

    .deadline-table th,
    .deadline-table td {
      text-align: left;
      padding: 0.5rem 0.6rem;
      border-bottom: 1px solid #e2e8f0;
    }

    .deadline-table th {
      background: #f1f5f9;
      color: #334155;
      font-weight: 600;
      font-size: 0.72rem;
      text-transform: uppercase;
    }

    .rollover {
      display: block;
      color: #64748b;
      font-size: 0.7rem;
    }

    .status-badge {
      display: inline-block;
      padding: 0.16rem 0.45rem;
      border-radius: 999px;
      font-size: 0.68rem;
      font-weight: 700;
      background: #fef3c7;
      color: #92400e;
    }

    .status-badge.verified {
      background: #dcfce7;
      color: #166534;
    }

    .verified-meta {
      color: #166534;
      font-size: 0.72rem;
    }

    .muted {
      color: #94a3b8;
      font-size: 0.74rem;
    }
  `,
})
export class PortfolioPageComponent {
  readonly session = inject(SessionContextService);
  private readonly api = inject(DocketingApiService);

  readonly assets = signal<IpAssetDto[]>([]);
  readonly loading = signal(false);
  readonly submitting = signal(false);
  readonly verifyingId = signal<string | null>(null);
  readonly selectedFile = signal<File | null>(null);
  readonly fileError = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);
  private fileInputEl: HTMLInputElement | null = null;

  readonly hasTenant = computed(() => this.session.tenantId().length > 0);
  readonly isIpManager = computed(() => this.session.role() === 'IP_MANAGER');
  readonly unverifiedCount = computed(() =>
    this.assets().reduce(
      (sum, asset) =>
        sum + asset.docketEvents.filter((e) => e.verificationStatus === 'UNVERIFIED').length,
      0,
    ),
  );

  private readonly formModel = signal<AddAssetFormModel>({
    assetType: 'PATENT',
    jurisdictionCode: 'US',
    title: '',
    officialNumber: '',
    grantDate: new Date().toISOString().slice(0, 10),
    filingDate: '',
  });

  readonly assetForm = form(this.formModel, (path) => {
    required(path.jurisdictionCode);
    pattern(path.jurisdictionCode, /^[A-Za-z]{2}$/);
    required(path.title);
    maxLength(path.title, 250);
    required(path.officialNumber);
    maxLength(path.officialNumber, 64);
    required(path.grantDate);
  });

  constructor() {
    if (this.hasTenant()) {
      void this.loadAssets();
    }
  }

  captureFileInput(el: HTMLInputElement): void {
    this.fileInputEl = el;
  }

  onFileSelected(event: Event): void {
    this.fileError.set(null);
    const input = event.target as HTMLInputElement;
    this.fileInputEl = input;
    const file = input.files?.[0] ?? null;

    if (!file) {
      this.selectedFile.set(null);
      return;
    }

    if (file.type !== 'application/pdf' && !file.name.toLowerCase().endsWith('.pdf')) {
      this.fileError.set('Only PDF files (.pdf) are allowed.');
      this.selectedFile.set(null);
      input.value = '';
      return;
    }

    this.selectedFile.set(file);
  }

  async loadAssets(): Promise<void> {
    if (!this.hasTenant()) {
      this.assets.set([]);
      return;
    }

    this.loading.set(true);
    this.errorMessage.set(null);
    try {
      const list = await firstValueFrom(this.api.listAssets());
      this.assets.set(list);
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to load portfolio assets.'));
    } finally {
      this.loading.set(false);
    }
  }

  async onSubmitAsset(event: Event): Promise<void> {
    event.preventDefault();
    this.errorMessage.set(null);
    this.successMessage.set(null);

    await submit(this.assetForm, async () => {
      const value = this.formModel();
      this.submitting.set(true);
      try {
        const result = await firstValueFrom(
          this.api.createAsset({
            assetType: value.assetType,
            jurisdictionCode: value.jurisdictionCode.trim().toUpperCase(),
            title: value.title.trim(),
            officialNumber: value.officialNumber.trim().toUpperCase(),
            grantDate: value.grantDate,
            filingDate: value.filingDate ? value.filingDate : null,
          }),
        );

        const pdf = this.selectedFile();
        if (pdf) {
          await firstValueFrom(this.api.uploadDocument('ASSET', result.asset.id, pdf));
        }

        this.successMessage.set(
          `Created ${result.asset.officialNumber} with ${result.asset.docketEvents.length} calculated deadline(s).`,
        );
        this.formModel.set({
          assetType: value.assetType,
          jurisdictionCode: value.jurisdictionCode,
          title: '',
          officialNumber: '',
          grantDate: value.grantDate,
          filingDate: '',
        });
        this.selectedFile.set(null);
        if (this.fileInputEl) {
          this.fileInputEl.value = '';
        }
        await this.loadAssets();
      } catch (err) {
        this.errorMessage.set(this.extractError(err, 'Failed to create asset.'));
      } finally {
        this.submitting.set(false);
      }
    });
  }

  async verifyEvent(docketEventId: string): Promise<void> {
    this.verifyingId.set(docketEventId);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(this.api.verifyDocketEvent(docketEventId));
      this.successMessage.set(
        `Verified ${res.docketEvent.windowLabel} (outbox event queued for Payments).`,
      );
      await this.loadAssets();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to verify deadline.'));
    } finally {
      this.verifyingId.set(null);
    }
  }

  async downloadPdf(doc: DocumentAttachmentDto): Promise<void> {
    this.errorMessage.set(null);
    try {
      const blob = await firstValueFrom(this.api.downloadDocument(doc.id));
      const url = URL.createObjectURL(blob);
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = doc.fileName;
      anchor.click();
      URL.revokeObjectURL(url);
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to download PDF.'));
    }
  }

  formatBytes(bytes: number): string {
    if (bytes < 1024) {
      return `${bytes} B`;
    }
    if (bytes < 1024 * 1024) {
      return `${Math.round(bytes / 1024)} KB`;
    }
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  private extractError(err: unknown, fallback: string): string {
    if (err instanceof HttpErrorResponse) {
      const body = err.error as Partial<ProblemDetailsError> | null;
      if (body?.detail) {
        return body.detail;
      }
      if (typeof err.message === 'string' && err.message) {
        return err.message;
      }
    }
    return fallback;
  }
}
