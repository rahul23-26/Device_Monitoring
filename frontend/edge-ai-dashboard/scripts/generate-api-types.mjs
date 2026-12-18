// Writes src/app/core/api.models.ts from openapi.json. Refresh the contract first: npm run api:pull (API must be running).
import { readFileSync, writeFileSync } from 'node:fs';

const schemas = JSON.parse(readFileSync('openapi.json', 'utf8')).components.schemas;
const clean = (name) => name.replace(/[^A-Za-z0-9_]/g, '');
const array = (type) => (type.includes('|') ? `(${type})[]` : `${type}[]`);

function toType(schema) {
  if (!schema) return 'unknown';
  if (schema.$ref) return clean(schema.$ref.split('/').pop());
  if (schema.enum) return schema.enum.filter((v) => v !== null).map((v) => `'${v}'`).join(' | ');
  const union = schema.oneOf ?? schema.anyOf;
  if (union) return union.filter((s) => s.type !== 'null').map(toType).join(' | ');
  const types = [schema.type].flat().filter((t) => t && t !== 'null');
  if (types.includes('integer') || types.includes('number')) return 'number';
  if (types[0] === 'boolean' || types[0] === 'string') return types[0];
  if (types[0] === 'array') return array(toType(schema.items));
  if (typeof schema.additionalProperties === 'object') return `Record<string, ${toType(schema.additionalProperties)}>`;
  return 'unknown';
}

// The API leaves out null values, so a nullable property is an optional one here.
const nullable = (s) => [s.type].flat().includes('null') || (s.oneOf ?? s.anyOf ?? []).some((x) => x.type === 'null');

let out = '// Generated from openapi.json by scripts/generate-api-types.mjs. Do not edit.\n';
for (const [name, schema] of Object.entries(schemas)) {
  if (schema.properties && !schema.enum) {
    const required = schema.required ?? [];
    const lines = Object.entries(schema.properties).map(([k, v]) =>
      nullable(v) ? `  ${k}?: ${toType(v)} | null;` : `  ${k}${required.includes(k) ? '' : '?'}: ${toType(v)};`);
    out += `\nexport interface ${clean(name)} {\n${lines.join('\n')}\n}\n`;
  } else {
    out += `\nexport type ${clean(name)} = ${toType(schema)};\n`;
  }
}
writeFileSync('src/app/core/api.models.ts', out);
console.log(`${Object.keys(schemas).length} types written`);
