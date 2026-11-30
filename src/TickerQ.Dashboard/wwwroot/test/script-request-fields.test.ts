import test from 'node:test';
import assert from 'node:assert/strict';
import { parseFieldValue, readRequestFields, scriptRequestPayload, writeRequestFields } from '../src/lib/script-request-fields.ts';
const schema = { type: 'object', properties: { metric: { type: 'string', examples: ['queue-depth'] }, value: { type: 'number', examples: [120] }, warnAbove: { type: 'number', examples: [100] }, failAbove: { type: 'number', examples: [500] } }, required: ['metric', 'value', 'warnAbove', 'failAbove'], additionalProperties: false };
test('metric contract round-trips and populates the test payload', () => {
  const model = readRequestFields(JSON.stringify(schema))!;
  assert.equal(model.fields.length, 4);
  assert.ok(model.fields.every(f => f.required));
  assert.deepEqual(JSON.parse(writeRequestFields(model, model.fields)), schema);
  assert.deepEqual(JSON.parse(scriptRequestPayload(JSON.stringify(schema))), { metric: 'queue-depth', value: 120, warnAbove: 100, failAbove: 500 });
});
test('field edits preserve metadata and update required names', () => {
  const model = readRequestFields(JSON.stringify({ ...schema, title: 'Metrics', additionalProperties: true }))!;
  const result = JSON.parse(writeRequestFields(model, model.fields.slice(0, 2).map(f => f.name === 'metric' ? { ...f, name: 'metricName' } : { ...f, required: false })));
  assert.deepEqual(result.required, ['metricName']);
  assert.equal(result.properties.metric, undefined);
  assert.equal(result.additionalProperties, true);
  assert.equal(result.title, 'Metrics');
});
test('advanced constraints and malformed schemas cannot be simplified destructively', () => {
  for (const contract of [
    { ...schema, anyOf: [{ required: ['metric'] }] },
    { type: 'object', properties: { count: { type: 'number', minimum: 5 } } },
    { type: 'object', properties: { mode: { type: 'string', enum: ['fast', 'slow'] } } },
    { type: 'object', properties: { nested: { type: 'object', properties: {} } } },
    { type: 'object', properties: { items: { type: 'array', items: { type: 'string' } } } },
    { type: 'object', properties: {}, required: ['missing'] },
    { type: 'object', additionalProperties: { type: 'string' } },
    { type: 'object', properties: { nullable: { type: ['string', 'null'] } } },
    { type: 'array' },
  ]) assert.equal(readRequestFields(JSON.stringify(contract)), null);
  assert.equal(readRequestFields('{broken'), null);
});
test('new schemas handle duplicate/prototype names and zero, false and empty examples', () => {
  const model = readRequestFields(null)!;
  const fields = [
    { name: '__proto__', type: 'string' as const, required: true, examples: [''] },
    { name: 'count', type: 'integer' as const, required: false, examples: [0] },
    { name: 'enabled', type: 'boolean' as const, required: false, examples: [false] },
  ];
  const json = writeRequestFields(model, fields);
  assert.ok(Object.hasOwn(JSON.parse(json).properties, '__proto__'));
  assert.equal(readRequestFields(json)?.fields.length, 3);
  const example = JSON.parse(scriptRequestPayload(json));
  assert.equal(example.__proto__, ''); assert.equal(example.count, 0); assert.equal(example.enabled, false);
  assert.throws(() => writeRequestFields(model, [fields[0], fields[0]]), /unique name/);
  assert.equal(scriptRequestPayload(null), '');
});
test('examples keep their declared types and reject invalid numeric input', () => {
  assert.equal(parseFieldValue('string', '120'), '120');
  assert.equal(parseFieldValue('number', '120.5'), 120.5);
  assert.equal(parseFieldValue('integer', '120'), 120);
  assert.equal(parseFieldValue('boolean', 'false'), false);
  for (const value of ['', 'NaN', '1e999', '"120"', 'null', 'true']) assert.throws(() => parseFieldValue('number', value));
  assert.throws(() => parseFieldValue('integer', '1.5'));
  assert.throws(() => parseFieldValue('boolean', '0'));
});


test('saved defaults survive reopening and take precedence over examples in test payloads', () => {
  const model = readRequestFields(JSON.stringify(schema))!;
  const json = writeRequestFields(model, model.fields.map(f => ({ ...f, default: f.name === 'metric' ? 'saved-metric' : 0 })));
  const reopened = readRequestFields(json)!;
  assert.deepEqual(JSON.parse(writeRequestFields(reopened, reopened.fields)), JSON.parse(json));
  assert.deepEqual(JSON.parse(scriptRequestPayload(json)), { metric: 'saved-metric', value: 0, warnAbove: 0, failAbove: 0 });
});
test('false and empty-string defaults are retained and invalid typed defaults use the advanced editor', () => {
  const model = readRequestFields(null)!;
  const json = writeRequestFields(model, [
    { name: 'enabled', type: 'boolean', required: true, default: false },
    { name: 'text', type: 'string', required: false, default: '' },
    { name: 'unset', type: 'number', required: false },
  ]);
  assert.deepEqual(JSON.parse(scriptRequestPayload(json)), { enabled: false, text: '' });
  assert.equal(readRequestFields('{"type":"object","properties":{"count":{"type":"number","default":"wrong"}}}'), null);
});
