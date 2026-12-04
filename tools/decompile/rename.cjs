// Applies a rename map to a converted file, scope-aware (Babel scope.rename), then formats it with Prettier.
//
// Map format (JSON):  { "<Label>": { "<old>": "<new>", "<old>#2": "<new>", ... }, ... }
//   <Label> is the nearest enclosing *named* function/method/variable of the declaration
//           ("*" = module level). Nested labels can be written "Outer>Inner".
//   "<old>#n" renames only the n-th declaration of <old> inside that label (in source order).
// Usage: node rename.cjs <inFile> <mapFile> <outFile>
//        node rename.cjs --list <inFile>        lists bindings per label (to write a map)
const fs = require("fs");
const parser = require("@babel/parser");
const traverse = require("@babel/traverse").default;
const generate = require("@babel/generator").default;
const t = require("@babel/types");

const args = process.argv.slice(2);
const listOnly = args[0] === "--list";
const [inFile, mapFile, outFile] = listOnly ? [args[1]] : args;
const code = fs.readFileSync(inFile, "utf8");
const ast = parser.parse(code, { sourceType: "module", plugins: ["jsx", "typescript"] });

function labelOf(path) {
  const names = [];
  for (let p = path; p; p = p.parentPath) {
    if (p.isProgram()) break;
    let name = null;
    if (p.isFunctionDeclaration() || p.isClassDeclaration()) name = p.node.id?.name;
    else if ((p.isFunctionExpression() || p.isArrowFunctionExpression()) && p.parentPath.isVariableDeclarator()) name = p.parentPath.node.id.name;
    else if ((p.isFunctionExpression() || p.isArrowFunctionExpression()) && p.parentPath.isObjectProperty() && t.isIdentifier(p.parentPath.node.key)) name = p.parentPath.node.key.name;
    else if (p.isClassMethod() || p.isObjectMethod()) name = t.isIdentifier(p.node.key) ? p.node.key.name : null;
    if (name) names.unshift(name);
  }
  return names.length ? names.join(">") : "*";
}

// collect bindings: label -> [{ name, binding, order }]
const byLabel = new Map();
traverse(ast, {
  Scope(p) {
    for (const [name, binding] of Object.entries(p.scope.bindings)) {
      if (binding.__seen) continue;
      binding.__seen = true;
      const label = labelOf(binding.path.isProgram() ? binding.path : binding.path.parentPath ?? binding.path);
      const list = byLabel.get(label) ?? [];
      list.push({ name, binding, start: binding.identifier.start ?? 0, kind: binding.kind });
      byLabel.set(label, list);
    }
  }
});
for (const list of byLabel.values()) list.sort((a, b) => a.start - b.start);

if (listOnly) {
  for (const [label, list] of [...byLabel.entries()].sort()) {
    const short = list.filter(b => b.name.length <= 2 || /^(Comp[A-Z]?|_[a-z]?)$/.test(b.name));
    if (short.length) console.log(label.padEnd(40), short.map(b => b.name).join(" "));
  }
  process.exit(0);
}

const map = JSON.parse(fs.readFileSync(mapFile, "utf8"));
const problems = [];
const planned = [];
// resolve every entry to a binding first (so earlier renames do not change matching)
for (const [label, renames] of Object.entries(map)) {
  const candidates = label === "**" ? [...byLabel.values()].flat() : byLabel.get(label);
  if (!candidates) { problems.push(`label not found: ${label}`); continue; }
  for (const [key, next] of Object.entries(renames)) {
    const [old, nth] = key.split("#");
    const matches = candidates.filter(b => b.name === old);
    if (!matches.length) { problems.push(`${label}: no binding ${old}`); continue; }
    const chosen = nth ? [matches[Number(nth) - 1]].filter(Boolean) : matches;
    if (!chosen.length) problems.push(`${label}: no ${key}`);
    for (const c of chosen) planned.push({ ...c, next, label });
  }
}
for (const p of planned) {
  const scope = p.binding.scope;
  if (scope.getBinding(p.name) !== p.binding) { problems.push(`${p.label}: ${p.name} moved`); continue; }
  // refuse renames that would capture/shadow another variable
  let clash = scope.hasBinding(p.next) && scope.getBinding(p.next) !== p.binding;
  for (const ref of p.binding.referencePaths) {
    const other = ref.scope.getBinding(p.next);
    if (other && other !== p.binding) clash = true;
  }
  scope.traverse(scope.block, { Scope(s) { if (s.scope !== scope && s.scope.hasOwnBinding(p.next)) { clash = true; s.stop(); } } });
  if (clash) { problems.push(`${p.label}: ${p.name} -> ${p.next} would clash`); continue; }
  scope.rename(p.name, p.next);
}
// object shorthand after renames: `{ value: value }` -> `{ value }`
traverse(ast, {
  ObjectProperty(p) {
    const { key, value } = p.node;
    if (!p.node.computed && t.isIdentifier(key) && t.isIdentifier(value) && key.name === value.name) p.node.shorthand = true;
  }
});

const output = generate(ast, { jsescOption: { minimal: true } }).code;
(async () => {
  const prettier = require("prettier");
  const formatted = await prettier.format(output, {
    parser: "babel-ts", printWidth: 120, semi: true, singleQuote: false, trailingComma: "none", arrowParens: "avoid"
  });
  fs.writeFileSync(outFile, formatted);
  if (problems.length) console.error(problems.join("\n"));
})();
