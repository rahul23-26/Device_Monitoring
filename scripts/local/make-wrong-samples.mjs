// Writes training data that does not describe this machine: every metric of the recorded samples is scaled to a tenth,
// as if it came from a much smaller, idle machine. A model trained on it finds almost everything on the real machine
// abnormal. Used to check that such a version is rolled back.
//   node scripts/local/make-wrong-samples.mjs <recorded.csv> <wrong.csv>
import { readFileSync, writeFileSync } from 'node:fs';
const [from, to] = process.argv.slice(2);
const [header, ...rows] = readFileSync(from, 'utf8').trim().split(/\r?\n/);
const out = rows.map((row) => {
  const [time, ...values] = row.split(',');
  return [time, ...values.map((v) => (Number(v) * 0.1).toFixed(3))].join(',');
});
writeFileSync(to, [header, ...out].join('\n') + '\n');
console.log(`${out.length} rows written to ${to}`);
