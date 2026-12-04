// Webpack 5 "deterministic" export-name mangling (MangleExportsPlugin + assignDeterministicIds, FNV-1a numberHash).
// The original build shortened export names with it, so a name gets the same short key in every module with a
// similar export count (Root -> bL, Content -> UC, ...). Matching keys against a package's real export names
// recovers which export the minified code uses.
const START = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ_$";
const CONT = START + "0123456789";

function numberToIdentifier(n) {
  if (n >= START.length) return numberToIdentifier(n % START.length) + continuation(Math.floor(n / START.length));
  return START[n];
}
function continuation(n) {
  if (n >= CONT.length) return continuation(n % CONT.length) + continuation(Math.floor(n / CONT.length));
  return CONT[n];
}
function fnv1a31(str) {
  let hash = 2166136261;
  for (let i = 0; i < str.length; i++) {
    hash ^= str.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return hash & 0x7fffffff;
}
const RANGES = [START.length, START.length * CONT.length, START.length * CONT.length * CONT.length];

/** All (range, salt) attempts of `name` that produce `key`. */
function matches(name, key, maxSalt = 4) {
  if (name === key) return ["kept"];
  const hits = [];
  for (const range of RANGES)
    for (let salt = 0; salt <= maxSalt; salt++)
      if (numberToIdentifier(fnv1a31(name + salt) % range) === key) hits.push(`${range}:${salt}`);
  return hits;
}

/** Candidate real names for a minified key, best (salt 0) first. */
function candidates(key, names) {
  return names
    .map(name => ({ name, hits: matches(name, key) }))
    .filter(c => c.hits.length)
    .sort((a, b) => Math.min(...a.hits.map(h => +h.split(":")[1] || 0)) - Math.min(...b.hits.map(h => +h.split(":")[1] || 0)));
}

module.exports = { fnv1a31, numberToIdentifier, matches, candidates };

if (require.main === module) {
  const [key, ...names] = process.argv.slice(2);
  for (const c of candidates(key, names)) console.log(c.name, c.hits.join(" "));
}
