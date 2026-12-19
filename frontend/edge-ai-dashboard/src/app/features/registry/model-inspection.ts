import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiClient } from '../../core/api-client';
import { AuthService } from '../../core/auth.service';
import { Loader } from '../../core/loader';
import { ModelInspectionDto, ModelTensorDto } from '../../core/registry.models';
import { Feedback } from '../../shared/dialogs';
import { LIST_UI } from '../../shared/ui';
import { REGISTRY_STYLES } from './registry-styles';

const VALIDATION_WORDS: Record<string, string> = {
  structure: 'The file is a readable model', operator_set: 'Operator set', operators: 'Operators', external_data: 'Files beside the model', signature: 'Inputs and outputs', input_shapes: 'Shapes of the inputs',
  declared_inputs: 'Inputs as entered at upload', declared_outputs: 'Outputs as entered at upload',
};

/** What the platform read out of the model file itself: its inputs, outputs, operators and what they require. Nothing here is typed in by a person. */
@Component({
  selector: 'app-model-inspection',
  imports: [LIST_UI, RouterLink],
  template: `
    <section class="card">
      <div class="card-head">
        <h2>{{ 'Read from the Model File' | tr }}</h2>
        <div class="actions">
          <a class="btn small" routerLink="/compatibility" [queryParams]="{ model: modelId(), version: versionId() }"><app-icon name="check-square" [size]="14" />{{ 'Check Devices' | tr }}</a>
          @if (canManage) {<button type="button" class="btn small" [disabled]="busy()" (click)="inspect()">@if (busy()) {<app-icon name="loader" [spin]="true" [size]="14" />} @else {<app-icon name="refresh" [size]="14" />}{{ 'Inspect Again' | tr }}</button>}
        </div>
      </div>
      @if (inspection.data(); as i) {
        @if (i.inspected) {
          <dl class="facts">
            <dt>{{ 'Format' | tr }}</dt><dd>{{ i.format }}@if (i.irVersion) {, IR {{ i.irVersion }}}</dd>
            <dt>{{ 'Made with' | tr }}</dt><dd>{{ i.producerName || ('Not stated in the file' | tr) }}@if (i.producerVersion) { {{ i.producerVersion }}}</dd>
            <dt>{{ 'Operator sets' | tr }}</dt><dd>@for (o of i.opsets ?? []; track o.domain) {<span class="chip mono">{{ o.domain || 'ai.onnx' }} {{ o.version }}</span> } @empty {{{ 'None stated' | tr }}}</dd>
            <dt>{{ 'Size of the graph' | tr }}</dt><dd>{{ i.nodeCount ?? 0 }} {{ 'operations' | tr }}, {{ i.initializerElements ?? 0 }} {{ 'stored numbers' | tr }}</dd>
            @if (i.externalFiles?.length) {<dt>{{ 'Files beside the model' | tr }}</dt><dd class="mono">{{ i.externalFiles!.join(', ') }}</dd>}
            @if (i.description) {<dt>{{ 'Description in the file' | tr }}</dt><dd>{{ i.description }}</dd>}
            @if (i.extractedAt) {<dt>{{ 'Read' | tr }}</dt><dd>{{ i.extractedAt | as: 'date' }}</dd>}
          </dl>
          <div class="grid io">
            <div>
              <h3>{{ 'Inputs' | tr }}</h3>
              <div class="table-wrap"><table><thead><tr><th>{{ 'Name' | tr }}</th><th>{{ 'Type' | tr }}</th><th>{{ 'Shape' | tr }}</th></tr></thead><tbody>
                @for (t of i.inputs; track t.ordinal) {<tr><td class="mono">{{ t.name }}</td><td class="mono">{{ t.elementType }}</td><td class="mono">{{ shape(t) }}</td></tr>} @empty {<tr><td colspan="3" class="muted">{{ 'None' | tr }}</td></tr>}
              </tbody></table></div>
            </div>
            <div>
              <h3>{{ 'Outputs' | tr }}</h3>
              <div class="table-wrap"><table><thead><tr><th>{{ 'Name' | tr }}</th><th>{{ 'Type' | tr }}</th><th>{{ 'Shape' | tr }}</th></tr></thead><tbody>
                @for (t of i.outputs; track t.ordinal) {<tr><td class="mono">{{ t.name }}</td><td class="mono">{{ t.elementType }}</td><td class="mono">{{ shape(t) }}</td></tr>} @empty {<tr><td colspan="3" class="muted">{{ 'None' | tr }}</td></tr>}
              </tbody></table></div>
            </div>
          </div>
          <p class="muted">{{ 'A "?" or a name in a shape is a size the model leaves open, such as the number of rows.' | tr }}</p>
          @if (i.operators?.length) {
            <h3>{{ 'Operators' | tr }}</h3>
            <div class="chips">@for (o of i.operators; track o.domain + o.type) {<span class="chip mono">{{ o.domain && o.domain !== 'ai.onnx' ? o.domain + '.' : '' }}{{ o.type }} × {{ o.count }}</span>}</div>
          }
        } @else {
          <p class="tipbox warning"><app-icon name="warning" [size]="16" /><span>{{ 'This file has not been read as a model. Until it is, a compatibility check answers "unknown" for it.' | tr }}</span></p>
        }
        @if (i.validation.length) {
          <h3>{{ 'Checks of the file' | tr }}</h3>
          <div class="table-wrap"><table><thead><tr><th>{{ 'Check' | tr }}</th><th>{{ 'Outcome' | tr }}</th><th>{{ 'Detail' | tr }}</th></tr></thead><tbody>
            @for (v of i.validation; track v.check) {<tr><td>{{ word(v.check) | tr }}<small class="mono">{{ v.check }}</small></td><td><app-badge [value]="v.outcome === 'Pass' || v.outcome === 'Warning' || v.outcome === 'Fail' ? v.outcome : 'Deprecated'" [text]="v.outcome" /></td><td>{{ v.detail }}</td></tr>}
          </tbody></table></div>
        }
      } @else {<app-state [loader]="inspection" [lines]="4" />}
    </section>
  `,
  styles: [REGISTRY_STYLES, `h3 { font-size: 13.5px; margin: 18px 0 8px; } .io { margin-top: 6px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ModelInspection {
  private readonly api = inject(ApiClient);
  private readonly feedback = inject(Feedback);
  readonly canManage = inject(AuthService).can('models.manage');
  readonly modelId = input.required<string>();
  readonly versionId = input.required<string>();
  readonly busy = signal(false);
  readonly inspection = new Loader(() => this.api.get<ModelInspectionDto>(`models/${this.modelId()}/versions/${this.versionId()}/inspection`));

  constructor() {
    effect(() => {
      this.modelId();
      this.versionId();
      untracked(() => {
        this.inspection.data.set(undefined);
        this.inspection.load();
      });
    });
  }

  word = (check: string): string => VALIDATION_WORDS[check] ?? check.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase());
  shape = (t: ModelTensorDto): string => (t.shape ? `[${t.shape.map((d) => (d === null || d === -1 ? '?' : d)).join(', ')}]` : 'not stated');

  inspect(): void {
    this.busy.set(true);
    this.api.post<ModelInspectionDto>(`models/${this.modelId()}/versions/${this.versionId()}/inspect`).subscribe({
      next: (result) => {
        this.busy.set(false);
        this.inspection.data.set(result);
        this.feedback.done('Model file read again');
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.feedback.failed(e);
      },
    });
  }
}
