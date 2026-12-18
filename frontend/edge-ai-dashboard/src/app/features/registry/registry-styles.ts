/** Styles the registry pages share: a note box, the settings editor and the result of a compatibility check. */
export const REGISTRY_STYLES = `
  .tipbox { display: flex; gap: 10px; align-items: flex-start; margin: 0 0 12px; padding: 11px 14px; border-radius: 10px; background: var(--sunken); font-size: 13.5px; max-width: 96ch; }
  .tipbox app-icon { margin-top: 2px; color: var(--accent); flex: none; }
  .tipbox.warning { background: var(--warning-soft); }
  .tipbox.warning app-icon { color: var(--warning); }
  .tipbox.critical { background: var(--critical-soft); }
  .tipbox.critical app-icon { color: var(--critical); }
  .tipbox span { min-width: 0; overflow-wrap: anywhere; }
  textarea.mono { font-size: 12.5px; line-height: 1.5; tab-size: 2; }
  td small { display: block; color: var(--muted); }
  .choices { display: grid; gap: 12px; grid-template-columns: repeat(auto-fit, minmax(min(100%, 250px), 1fr)); margin-bottom: 16px; }
  .choice { display: grid; gap: 4px; text-align: left; padding: 14px 16px; border: 1px solid var(--line); border-radius: var(--radius); background: var(--surface); color: var(--text); font: inherit; cursor: pointer; }
  .choice:hover { border-color: var(--accent); }
  .choice[aria-pressed='true'] { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); }
  .choice strong { font-weight: 600; }
  .choice small { color: var(--muted); }
`;
