// Just enough of vitest to run the website's engine.test.ts inside Jint (see build.mjs).
const results = [];
let prefix = "";
const eq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const sub = (a, b) => b !== null && typeof b === "object"
  ? a !== null && typeof a === "object" && Object.keys(b).every(k => sub(a[k], b[k]))
  : eq(a, b);
function fail(msg) { throw new Error(msg); }
export function describe(name, fn) { const p = prefix; prefix = p + name + " › "; fn(); prefix = p; }
export function it(name, fn) {
  try { fn(); results.push({ name: prefix + name, ok: true }); }
  catch (e) { results.push({ name: prefix + name, ok: false, error: String(e && e.message || e) }); }
}
export const test = it;
export function expect(actual) {
  return {
    toBe: x => Object.is(actual, x) || fail(`expected ${JSON.stringify(actual)} to be ${JSON.stringify(x)}`),
    toEqual: x => eq(actual, x) || fail(`expected ${JSON.stringify(actual)} to equal ${JSON.stringify(x)}`),
    toBeNull: () => actual === null || fail(`expected ${JSON.stringify(actual)} to be null`),
    toBeCloseTo: (x, d = 2) => Math.abs(actual - x) < Math.pow(10, -d) / 2 || fail(`expected ${actual} to be close to ${x}`),
    toHaveLength: n => actual.length === n || fail(`expected length ${actual.length} to be ${n}`),
    toMatchObject: x => sub(actual, x) || fail(`expected ${JSON.stringify(actual)} to match ${JSON.stringify(x)}`),
  };
}
globalThis.__engineTestResults = results;
