import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { FeedbackHost } from './shared/dialogs';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, FeedbackHost],
  template: `<router-outlet /><app-feedback />`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {}
