import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { HttpEventType } from '@angular/common/http';
import { ApiClient } from '../core/api-client';
import { DocumentDto } from '../core/api.models';
import { save } from '../core/download';
import { AsPipe } from '../core/format';
import { Loader } from '../core/loader';
import { Feedback } from './dialogs';
import { State } from './ui';

/** Files that belong to a model, a device or a rollout. */
@Component({
  selector: 'app-documents',
  imports: [State, AsPipe],
  template: `
    <section class="card">
      <div class="card-head">
        <h2>Documents</h2>
        @if (manage()) {
          <label class="btn small" [class.busy]="busy()">{{ busy() ? 'Uploading…' : 'Add file' }}<input type="file" aria-label="Add file" accept=".pdf,.docx,.xlsx,.csv,.txt,.md,.png,.jpg,.jpeg" [disabled]="busy()" (change)="upload($any($event.target))" /></label>
        }
      </div>
      @if (files.data(); as list) {
        @if (list.length) {
          <div class="table-wrap"><table><tbody>
            @for (d of list; track d.id) {
              <tr><td><button type="button" class="btn link" (click)="open(d)">{{ d.fileName }}</button><small>{{ d.description }}</small></td><td class="num nowrap">{{ d.sizeBytes | as: 'bytes' }}</td><td>{{ d.uploadedByName }}<small>{{ d.uploadedAt | as: 'ago' }}</small></td><td class="num">@if (manage()) {<button type="button" class="btn small" [attr.aria-label]="'Delete ' + d.fileName" (click)="remove(d)">Delete</button>}</td></tr>
            }
          </tbody></table></div>
        } @else {<p class="muted">No files. Test reports, site photos or instructions can be kept here.</p>}
      } @else {<app-state [loader]="files" [lines]="2" />}
    </section>
  `,
  styles: `
    label { position: relative; overflow: hidden; }
    label:focus-within { outline: 2px solid var(--accent); outline-offset: 2px; }
    label input { position: absolute; inset: 0; opacity: 0; cursor: pointer; width: 100%; }
    .busy { opacity: .5; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Documents {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly entityType = input.required<'Model' | 'Device' | 'DeploymentCampaign'>();
  readonly entityId = input.required<string>();
  readonly manage = input(false);
  readonly busy = signal(false);
  readonly files = new Loader(() => this.api.get<DocumentDto[]>('documents', { entityType: this.entityType(), entityId: this.entityId() }));

  constructor() {
    effect(() => {
      this.entityId();
      untracked(() => this.files.load());
    });
  }

  upload(field: HTMLInputElement): void {
    const file = field.files?.[0];
    field.value = '';
    if (!file) return;
    const form = new FormData();
    form.set('entityType', this.entityType());
    form.set('entityId', this.entityId());
    form.set('file', file);
    this.busy.set(true);
    this.api.upload<DocumentDto>('documents', form).subscribe({
      next: (e) => {
        if (e.type === HttpEventType.Response) {
          this.busy.set(false);
          this.feedback.done(`${file.name} added`);
          this.files.load();
        }
      },
      error: (e) => {
        this.busy.set(false);
        this.feedback.failed(e);
      },
    });
  }

  open(d: DocumentDto): void {
    this.api.download(`documents/${d.id}/content`).subscribe({ next: (blob) => save(blob, d.fileName), error: (e) => this.feedback.failed(e) });
  }

  async remove(d: DocumentDto): Promise<void> {
    if ((await this.feedback.confirm({ title: `Delete ${d.fileName}`, text: 'The file is removed for everyone.', confirm: 'Delete file', danger: true })) !== null) {
      this.api.delete(`documents/${d.id}`).subscribe({ next: () => { this.feedback.done('File deleted'); this.files.load(); }, error: (e) => this.feedback.failed(e) });
    }
  }
}
