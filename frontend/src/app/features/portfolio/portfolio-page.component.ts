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
    <section class="hero">
      <div class="hero-inner">
        <div>
          <p class="hero-eyebrow">BR-02 &middot; BR-09 &middot; Portfolio &amp; Docketing</p>
          <h1 class="hero-title">IP Portfolio, Deadlines &amp; Grant PDFs</h1>
          <p class="hero-subtitle">
            Track patents and trademarks across jurisdictions, attach SHA-256 verified Grant PDFs to Blob Storage, and verify deterministically calculated renewal deadlines.
          </p>
        </div>

        <div class="hero-actions">
          <button
            type="button"
            class="btn btn-hero-ghost"
            (click)="loadAssets()"
            [disabled]="loading() || !hasTenant()"
          >
            {{ loading() ? 'Refreshing...' : 'Refresh Portfolio' }}
          </button>
        </div>
      </div>
    </section>

    <div class="page-container">
      <div class="kpi-grid">
        <div class="kpi-card navy">
          <span class="kpi-label">Tracked Assets</span>
          <strong class="kpi-value">{{ assets().length }}</strong>
          <span class="kpi-note">Patents &amp; trademarks in scope</span>
        </div>
        <div class="kpi-card gold">
          <span class="kpi-label">Unverified Deadlines</span>
          <strong class="kpi-value">{{ unverifiedCount() }}</strong>
          <span class="kpi-note">Awaiting IP_MANAGER review</span>
        </div>
        <div class="kpi-card green">
          <span class="kpi-label">Verified Deadlines</span>
          <strong class="kpi-value">{{ verifiedCount() }}</strong>
          <span class="kpi-note">Auto-quoted into Renewals</span>
        </div>
        <div class="kpi-card">
          <span class="kpi-label">Grant PDFs Stored</span>
          <strong class="kpi-value">{{ documentCount() }}</strong>
          <span class="kpi-note">Tenant-isolated Blob Storage</span>
        </div>
      </div>

      @if (!hasTenant()) {
        <div class="alert alert-warn">
          <span>No <strong>X-Tenant-Id</strong> is set. Onboard a tenant on <strong>Onboarding</strong> or paste a Tenant UUID into the header above.</span>
        </div>
      }

      @if (errorMessage()) {
        <div class="alert alert-error" role="alert">{{ errorMessage() }}</div>
      }

      @if (successMessage()) {
        <div class="alert alert-success" role="status">{{ successMessage() }}</div>
      }

      <div class="split-grid">
        <section class="card" aria-labelledby="add-asset-heading">
          <div class="card-header">
            <div>
              <h2 id="add-asset-heading" class="card-title">Add IP Asset</h2>
              <p class="card-subtitle">Calculates statutory windows with weekend rollover automatically.</p>
            </div>
            <span class="pill" [class.ok]="isIpManager()">
              Requires: IP_MANAGER
            </span>
          </div>

          <div class="card-body">
            @if (!isIpManager()) {
              <div class="alert alert-warn" style="margin-bottom: 16px;">
                <span>Current role is <strong>{{ session.role() }}</strong>. Switch to <strong>IP_MANAGER</strong> to add assets or verify deadlines.</span>
              </div>
            }

            <form (submit)="onSubmitAsset($event)" novalidate class="form-grid">
              <label class="field">
                <span>Asset Type</span>
                <select [formField]="assetForm.assetType">
                  <option value="PATENT">Patent</option>
                  <option value="TRADEMARK">Trademark</option>
                </select>
              </label>

              <label class="field">
                <span>Jurisdiction (2-Letter)</span>
                <input
                  type="text"
                  [formField]="assetForm.jurisdictionCode"
                  placeholder="US, EP, JP"
                />
                @if (assetForm.jurisdictionCode().touched() && assetForm.jurisdictionCode().invalid()) {
                  <small class="field-error">Enter a 2-letter code (e.g., US, EP, JP).</small>
                }
              </label>

              <label class="field span-2">
                <span>Title / Mark Name</span>
                <input
                  type="text"
                  [formField]="assetForm.title"
                  placeholder="Autonomous Navigation Actuator"
                />
                @if (assetForm.title().touched() && assetForm.title().invalid()) {
                  <small class="field-error">Title is required (max 250 characters).</small>
                }
              </label>

              <label class="field span-2">
                <span>Official Patent / Registration Number</span>
                <input
                  type="text"
                  [formField]="assetForm.officialNumber"
                  placeholder="US12345678B2"
                />
                @if (assetForm.officialNumber().touched() && assetForm.officialNumber().invalid()) {
                  <small class="field-error">Official number is required.</small>
                }
              </label>

              <label class="field">
                <span>Grant / Registration Date</span>
                <input type="date" [formField]="assetForm.grantDate" />
                @if (assetForm.grantDate().touched() && assetForm.grantDate().invalid()) {
                  <small class="field-error">Grant date is required.</small>
                }
              </label>

              <label class="field">
                <span>Filing Date (Optional &mdash; EP)</span>
                <input type="date" [formField]="assetForm.filingDate" />
              </label>

              <label class="field span-2">
                <span>Grant Certificate PDF (Optional)</span>
                <input
                  #fileInput
                  type="file"
                  accept="application/pdf,.pdf"
                  (change)="onFileSelected($event)"
                />
                @if (selectedFile()) {
                  <small class="field-hint">
                    Attached: <strong>{{ selectedFile()!.name }}</strong>
                    ({{ formatBytes(selectedFile()!.size) }})
                  </small>
                }
                @if (fileError()) {
                  <small class="field-error">{{ fileError() }}</small>
                }
              </label>

              <div class="span-2" style="margin-top: 6px;">
                <button
                  type="submit"
                  class="btn btn-gold btn-block"
                  [disabled]="submitting() || !hasTenant() || !isIpManager()"
                  (click)="captureFileInput(fileInput)"
                >
                  {{ submitting() ? 'Creating Asset...' : 'Create Asset & Calculate Deadlines' }}
                </button>
              </div>
            </form>
          </div>
        </section>

        <section class="card" aria-labelledby="portfolio-heading">
          <div class="card-header">
            <div>
              <h2 id="portfolio-heading" class="card-title">Portfolio Assets &amp; Deadlines</h2>
              <p class="card-subtitle">Verify any UNVERIFIED deadline to trigger an atomic Outbox renewal quote.</p>
            </div>
            <span class="badge badge-teal">{{ assets().length }} total</span>
          </div>

          <div class="card-body">
            @if (assets().length === 0 && !loading()) {
              <div class="empty-state">
                <p>No assets in this tenant portfolio yet.</p>
                <small>Create a US Patent, EP Patent, or Trademark on the left to generate deterministic renewal deadlines.</small>
              </div>
            }

            <div class="asset-list">
              @for (asset of assets(); track asset.id) {
                <article class="asset-card">
                  <div class="asset-top">
                    <div>
                      <div class="btn-row" style="margin-bottom: 6px;">
                        <span class="badge badge-teal">{{ asset.assetType }}</span>
                        <span class="badge badge-navy">{{ asset.jurisdictionCode }}</span>
                        <code class="official-no">{{ asset.officialNumber }}</code>
                      </div>
                      <h3>{{ asset.title }}</h3>
                      <p class="sub-text" style="margin: 4px 0 0;">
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
                          class="btn btn-outline btn-sm"
                          (click)="downloadPdf(doc)"
                          [title]="'SHA-256: ' + doc.sha256Hash"
                        >
                          Download {{ doc.fileName }}
                        </button>
                      }
                      @if (asset.documents.length === 0) {
                        <span class="sub-text">No Grant PDF attached</span>
                      }
                    </div>
                  </div>

                  <div class="table-wrap">
                    <table class="data-table">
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
                                <div class="sub-text" [title]="'Weekend rollover from ' + ev.rawDueDate">
                                  (raw {{ ev.rawDueDate }})
                                </div>
                              }
                            </td>
                            <td>{{ ev.graceEndDate }}</td>
                            <td><code>{{ ev.ruleVersion }}</code></td>
                            <td>
                              <span
                                class="status-badge"
                                [attr.data-status]="ev.verificationStatus"
                                [class.verified]="ev.verificationStatus === 'VERIFIED'"
                              >
                                {{ ev.verificationStatus }}
                              </span>
                            </td>
                            <td>
                              @if (ev.verificationStatus === 'UNVERIFIED' && isIpManager()) {
                                <button
                                  type="button"
                                  class="btn btn-primary btn-sm"
                                  (click)="verifyEvent(ev.id)"
                                  [disabled]="verifyingId() === ev.id"
                                >
                                  {{ verifyingId() === ev.id ? 'Verifying...' : 'Verify Deadline' }}
                                </button>
                              } @else if (ev.verificationStatus === 'VERIFIED') {
                                <small class="verified-meta">by {{ ev.verifiedByActorId }}</small>
                              } @else {
                                <small class="sub-text">IP_MANAGER only</small>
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
          </div>
        </section>
      </div>
    </div>
  `,
  styles: `
    .split-grid {
      display: grid;
      grid-template-columns: minmax(320px, 415px) 1fr;
      gap: 22px;
      align-items: start;
    }

    @media (max-width: 980px) {
      .split-grid {
        grid-template-columns: 1fr;
      }
    }

    .form-grid {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 14px;
    }

    .span-2 {
      grid-column: span 2;
    }

    .asset-list {
      display: flex;
      flex-direction: column;
      gap: 16px;
    }

    .asset-card {
      border: 1px solid var(--bg-border);
      border-left: 4px solid var(--bg-teal);
      border-radius: var(--radius-md);
      padding: 16px;
      background: var(--bg-surface-warm);
    }

    .asset-top {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: flex-start;
      gap: 12px;
      margin-bottom: 14px;
    }

    .official-no {
      font-size: 12.5px;
      font-weight: 700;
      color: var(--bg-navy);
      background: #ffffff;
      border: 1px solid var(--bg-border);
      padding: 2px 8px;
      border-radius: 6px;
    }

    .asset-card h3 {
      margin: 0;
      font-size: 16px;
      font-weight: 800;
      color: var(--bg-navy);
    }

    .asset-docs {
      display: flex;
      flex-direction: column;
      align-items: flex-end;
      gap: 6px;
    }

    .verified-meta {
      color: var(--success);
      font-size: 12px;
      font-weight: 700;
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
  readonly verifiedCount = computed(() =>
    this.assets().reduce(
      (sum, asset) =>
        sum + asset.docketEvents.filter((e) => e.verificationStatus === 'VERIFIED').length,
      0,
    ),
  );
  readonly documentCount = computed(() =>
    this.assets().reduce((sum, asset) => sum + asset.documents.length, 0),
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
