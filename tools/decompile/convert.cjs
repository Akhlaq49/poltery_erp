// Converts one decoded module of the original client build into readable ES module source:
//   - `var x = require("./N.js")` + `x.key` uses  →  `import { RealName } from "<package or @/path>"`
//   - `jsx(type, props, key)` calls               →  JSX syntax
//   - minified export names                       →  the real names from map.json
// Local variable names are renamed afterwards with rename maps (see rename.cjs).
//
// Usage: node convert.cjs <decodedModulesDir> <moduleId> <outFile>
const fs = require("fs");
const path = require("path");
const parser = require("@babel/parser");
const traverse = require("@babel/traverse").default;
const generate = require("@babel/generator").default;
const t = require("@babel/types");

const [, , srcDir, moduleId, outFile] = process.argv;
const config = JSON.parse(fs.readFileSync(path.join(__dirname, "map.json"), "utf8"));
const icons = JSON.parse(fs.readFileSync(path.join(__dirname, "icons.json"), "utf8"));
const JSX_RUNTIME = "95155";

function moduleInfo(id) {
  if (icons[id]) return { from: "lucide-react", names: { A: icons[id] }, iconOnly: true };
  return config.modules[id] ?? null;
}

const code = fs.readFileSync(path.join(srcDir, `${moduleId}.js`), "utf8").replace(/\/\*webcrack:missing\*\//g, "");
const ast = parser.parse(code, { sourceType: "module", plugins: ["jsx"] });
const self = config.modules[moduleId] ?? { names: {} };
const warnings = [];

// import source -> { named: Map(real -> local), default: local, namespace: local, sideEffect }
const imports = new Map();
function addImport(from, kind, real, preferredLocal, scope) {
  const entry = imports.get(from) ?? { named: new Map(), default: null, namespace: null };
  imports.set(from, entry);
  if (kind === "default") {
    if (!entry.default) entry.default = uniqueName(scope, preferredLocal ?? real);
    return entry.default;
  }
  if (kind === "namespace") {
    if (!entry.namespace) entry.namespace = uniqueName(scope, preferredLocal ?? real);
    return entry.namespace;
  }
  if (!entry.named.has(real)) {
    if (from === "lucide-react" && (reserved.has(real) || appImportNames.has(real) || scope.hasBinding(real) || allBindingNames.has(real) || taken.has(real))) real = real + "Icon";
    if (!entry.named.has(real)) entry.named.set(real, from === "lucide-react" && real.endsWith("Icon") ? (taken.add(real), real) : uniqueName(scope, real));
  }
  return entry.named.get(real);
}
// every name bound anywhere in the module: an import must not be shadowed by a local variable
const allBindingNames = new Set();
traverse(ast, { Scope(p) { for (const name of Object.keys(p.scope.bindings)) allBindingNames.add(name); } });
// the module's own export names are reserved so imports never take them
const taken = new Set([...Object.values(self.names ?? {}), ...(self.defaultName ? [self.defaultName] : [])]);
const reserved = new Set(taken); // own export names
const appImportNames = new Set(); // names imported from the app's modules
function uniqueName(scope, name) {
  let candidate = name, n = 2;
  if (reserved.has(candidate) || scope.hasBinding(candidate) || allBindingNames.has(candidate)) candidate = name + "Primitive";
  while (taken.has(candidate) || scope.hasBinding(candidate) || allBindingNames.has(candidate) || scope.hasGlobal(candidate) && candidate !== name)
    candidate = `${name}${n++}`;
  taken.add(candidate);
  return candidate;
}

// Normalise: `import * as x from "./N.js"` -> `var x = require("./N.js")` (some modules were decoded that way)
for (const [index, node] of ast.program.body.entries()) {
  if (t.isImportDeclaration(node) && /^\.\/\d+\.js$/.test(node.source.value) && node.specifiers.length === 1 && t.isImportNamespaceSpecifier(node.specifiers[0])) {
    ast.program.body[index] = t.variableDeclaration("var", [
      t.variableDeclarator(t.identifier(node.specifiers[0].local.name), t.callExpression(t.identifier("require"), [t.stringLiteral(node.source.value)]))
    ]);
  }
}
// Icons defined inline with lucide's createLucideIcon (module 78340): `let s = require("./78340.js").A("wifi-off", [...])`
// or `var m = require("./78340.js"); ... m.A("phone", [...])` -> the lucide-react icon component.
const iconComponentName = name => name.split("-").map(part => part[0].toUpperCase() + part.slice(1)).join("");
traverse(ast, {
  CallExpression(p) {
    const callee = p.node.callee;
    if (!t.isMemberExpression(callee) || !t.isIdentifier(callee.property, { name: "A" })) return;
    const object = callee.object;
    const isCreateIcon = (isRequire(object) && requireId(object) === "78340") ||
      (t.isIdentifier(object) && (() => {
        const binding = p.scope.getBinding(object.name);
        const init = binding?.path.isVariableDeclarator() && binding.path.node.init;
        return init && isRequire(init) && requireId(init) === "78340";
      })());
    const [nameArg] = p.node.arguments;
    if (!isCreateIcon || !t.isStringLiteral(nameArg)) return;
    p.replaceWith(t.memberExpression(t.callExpression(t.identifier("require"), [t.stringLiteral("./lucide-icon.js")]), t.identifier(iconComponentName(nameArg.value))));
  }
});
// `let s = require("./lucide-icon.js").WifiOff` -> rename s to the icon import
traverse(ast, {
  VariableDeclarator(p) {
    const init = p.node.init;
    if (!t.isMemberExpression(init) || !isRequire(init.object) || init.object.arguments[0].value !== "./lucide-icon.js" || !t.isIdentifier(p.node.id)) return;
    const iconName = init.property.name;
    const local = addImport("lucide-react", "named", iconName, null, p.scope);
    p.scope.rename(p.node.id.name, local);
    p.remove();
  }
});
// drop now unused `var m = require("./78340.js")`
traverse(ast, { Program(p) { p.scope.crawl(); } });
traverse(ast, {
  VariableDeclarator(p) {
    if (p.node.init && isRequire(p.node.init) && requireId(p.node.init) === "78340" && !p.scope.getBinding(p.node.id.name)?.referenced) p.remove();
  }
});

let jsxBinding = null;
traverse(ast, {
  Program(programPath) {
    const scope = programPath.scope;
    // 0. Names imported from the app's own modules take precedence over library names (e.g. Calendar).
    for (const stmt of programPath.get("body")) {
      if (!stmt.isVariableDeclaration()) continue;
      for (const decl of stmt.node.declarations) {
        if (!decl.init || !isRequire(decl.init) || !t.isIdentifier(decl.id)) continue;
        const info = moduleInfo(requireId(decl.init));
        if (!info?.app) continue;
        for (const ref of scope.getBinding(decl.id.name)?.referencePaths ?? []) {
          const parent = ref.parent;
          if (t.isMemberExpression(parent) && parent.object === ref.node && !parent.computed) {
            const real = info.names?.[parent.property.name];
            if (real) appImportNames.add(real);
          }
        }
      }
    }
    // 1. Imports from require() declarations.
    for (const stmt of programPath.get("body")) {
      // bare `require("./N.js");`
      if (stmt.isExpressionStatement() && isRequire(stmt.node.expression)) {
        const id = requireId(stmt.node.expression);
        const info = moduleInfo(id);
        if (info?.sideEffect) imports.set(info.from, imports.get(info.from) ?? { named: new Map(), default: null, namespace: null, sideEffect: true });
        stmt.remove();
        continue;
      }
      if (!stmt.isVariableDeclaration()) continue;
      for (const decl of stmt.get("declarations")) {
        const init = decl.node.init;
        if (!init || !isRequire(init) || !t.isIdentifier(decl.node.id)) continue;
        const id = requireId(init);
        const local = decl.node.id.name;
        if (id === JSX_RUNTIME) { jsxBinding = local; decl.remove(); continue; }
        const info = moduleInfo(id);
        if (!info) { warnings.push(`no mapping for module ${id} (${local})`); continue; }
        const binding = scope.getBinding(local);
        // aliases created by webcrack for webpack interop: `var v = b;`
        const refs = [...binding.referencePaths];
        for (const ref of [...refs]) {
          const parent = ref.parentPath;
          if (parent.isVariableDeclarator() && parent.node.init === ref.node && t.isIdentifier(parent.node.id)) {
            const alias = scope.getBinding(parent.node.id.name);
            refs.push(...alias.referencePaths.map(r => Object.assign(r, { __alias: true })));
            parent.remove();
          }
        }
        for (const ref of refs) {
          if (ref.removed || ref.parentPath?.isVariableDeclarator()) continue;
          const parent = ref.parentPath;
          if (parent.isMemberExpression() && parent.node.object === ref.node && !parent.node.computed) {
            const key = parent.node.property.name;
            const real = info.names?.[key] ?? (info.keepKeys ? key : null);
            if (real && info.member) {
              // namespace style used by shadcn components: `import * as DialogPrimitive from ...` + `DialogPrimitive.Root`
              const ns = addImport(info.from, "namespace", null, info.member, scope);
              parent.replaceWith(t.memberExpression(t.identifier(ns), t.identifier(real)));
            } else if (real === "default" || key === "default" && info.default) {
              parent.replaceWith(t.identifier(addImport(info.from, "default", null, info.default, scope)));
            } else if (real) {
              parent.replaceWith(t.identifier(addImport(info.from, "named", real, null, scope)));
            } else if (info.namespace) {
              ref.replaceWith(t.identifier(addImport(info.from, "namespace", null, info.namespace, scope)));
            } else {
              warnings.push(`module ${id}: unmapped key ${key}`);
              ref.replaceWith(t.identifier(addImport(info.from, "namespace", null, `ns_${id}`, scope)));
            }
          } else if (info.default) {
            ref.replaceWith(t.identifier(addImport(info.from, "default", null, info.default, scope)));
          } else if (info.namespace) {
            ref.replaceWith(t.identifier(addImport(info.from, "namespace", null, info.namespace, scope)));
          } else {
            warnings.push(`module ${id}: direct use without default/namespace mapping`);
          }
        }
        if (!decl.removed) decl.remove();
      }
    }
    // 2. Export names.
    for (const [key, real] of Object.entries(self.names ?? {})) {
      if (scope.hasBinding(key) && key !== real) scope.rename(key, real);
    }
  }
});

// 3. jsx()/jsxs() calls -> JSX (post-order so children are converted first).
traverse(ast, {
  CallExpression: {
    exit(p) {
      const callee = p.node.callee;
      if (!jsxBinding || !t.isMemberExpression(callee) || !t.isIdentifier(callee.object, { name: jsxBinding })) return;
      const kind = callee.property.name;
      if (kind !== "jsx" && kind !== "jsxs") return;
      const [type, props, key] = p.node.arguments;
      p.replaceWith(toJsx(p, type, props, key));
    }
  }
});

// 4. Readability passes that do not change behaviour.
traverse(ast, {
  Program(programPath) {
    programPath.scope.crawl();
    // `export default function y()` -> the component's real name
    const defaultName = self.defaultName;
    for (const stmt of programPath.get("body")) {
      const decl = stmt.isExportDefaultDeclaration() && stmt.get("declaration");
      if (defaultName && decl && (decl.isFunctionDeclaration() || decl.isClassDeclaration()) && decl.node.id && decl.node.id.name !== defaultName)
        programPath.scope.rename(decl.node.id.name, defaultName);
    }
    programPath.scope.crawl();
    // `function Card() {}; export { Card as Zp }`  ->  `export function Card() {}`
    for (const stmt of programPath.get("body")) {
      if (!stmt.isExportNamedDeclaration() || stmt.node.declaration || stmt.node.source) continue;
      const keep = [];
      for (const spec of stmt.node.specifiers) {
        const local = spec.local.name;
        const binding = programPath.scope.getBinding(local);
        const exportedKey = spec.exported.name ?? spec.exported.value;
        const declStmt = binding?.path.isFunctionDeclaration() || binding?.path.isClassDeclaration() ? binding.path
          : binding?.path.isVariableDeclarator() && binding.path.parentPath.node.declarations.length === 1 ? binding.path.parentPath : null;
        if (declStmt && declStmt.parentPath.isProgram() && exportedKey === "default" && declStmt.isFunctionDeclaration()) {
          declStmt.replaceWith(t.exportDefaultDeclaration(declStmt.node));
        } else if (declStmt && declStmt.parentPath.isProgram() && (self.names?.[exportedKey] === local || exportedKey === local)) {
          declStmt.replaceWith(t.exportNamedDeclaration(declStmt.node, []));
        } else keep.push(spec);
      }
      if (keep.length) stmt.node.specifiers = keep; else stmt.remove();
    }
  },
  // `({ className: e, ...a })`  ->  `({ className, ...props })` when the property name is free in that scope
  ObjectPattern(p) {
    for (const prop of p.node.properties) {
      if (t.isRestElement(prop)) continue;
      if (prop.computed || !t.isIdentifier(prop.key)) continue;
      const value = t.isAssignmentPattern(prop.value) ? prop.value.left : prop.value;
      if (!t.isIdentifier(value) || value.name === prop.key.name || value.name.length > 2) continue;
      const binding = p.scope.getBinding(value.name);
      if (!binding || !canTake(binding, prop.key.name)) continue;
      binding.scope.rename(value.name, prop.key.name);
      if (t.isIdentifier(prop.value)) prop.shorthand = true;
    }
  },
  Function(p) {
    // rest props of a component: `function X({ a, ...e })` -> `...props`
    const first = p.node.params[0];
    if (!t.isObjectPattern(first)) return;
    const rest = first.properties.find(x => t.isRestElement(x));
    if (rest && t.isIdentifier(rest.argument) && rest.argument.name.length <= 2) {
      const binding = p.scope.getBinding(rest.argument.name);
      if (binding && canTake(binding, "props")) binding.scope.rename(rest.argument.name, "props");
    }
  },
  ObjectProperty(p) {
    const { key, value } = p.node;
    if (!p.node.computed && t.isIdentifier(key) && t.isIdentifier(value) && key.name === value.name) p.node.shorthand = true;
  },
  CatchClause(p) {
    const param = p.node.param;
    if (t.isIdentifier(param) && param.name.length <= 2 && canTake(p.scope.getBinding(param.name), "error"))
      p.scope.rename(param.name, "error");
  },
  VariableDeclarator(p) {
    // well-known hook / API results
    const id = p.node.id, init = p.node.init;
    if (!t.isIdentifier(id) || id.name.length > 2 || !init) return;
    const call = t.isAwaitExpression(init) ? init.argument : init;
    let name = null;
    if (t.isCallExpression(call) && t.isIdentifier(call.callee)) {
      name = { useRouter: "router", usePathname: "pathname", useSearchParams: "searchParams", useTheme: "theme",
        useSettings: "settingsContext", useBusinessMode: "businessMode", useUrlFilters: "urlFilters" }[call.callee.name] ?? null;
      if (call.callee.name === "fetch") name = "response";
    }
    if (t.isNewExpression(call) && t.isIdentifier(call.callee, { name: "URLSearchParams" })) name = "params";
    if (t.isAwaitExpression(init) && t.isCallExpression(call) && t.isMemberExpression(call.callee) && t.isIdentifier(call.callee.property, { name: "json" })) name = "data";
    if (!name) return;
    const binding = p.scope.getBinding(id.name);
    if (binding && canTake(binding, name)) binding.scope.rename(id.name, name);
  }
});

/** True when renaming `binding` to `name` cannot capture or shadow another variable. */
function canTake(binding, name) {
  if (!binding) return false;
  if (binding.scope.hasBinding(name)) return false; // also covers outer scopes and globals in use
  // a nested scope that references `binding` must not have its own `name`
  for (const ref of binding.referencePaths) if (ref.scope.hasBinding(name)) return false;
  let clash = false;
  binding.scope.traverse(binding.scope.block, {
    Scope(s) { if (s.scope.hasOwnBinding(name)) { clash = true; s.stop(); } }
  });
  return !clash && !t.isValidIdentifier(name) === false;
}

function isFragment(node) {
  return t.isMemberExpression(node) && t.isIdentifier(node.object, { name: jsxBinding }) && node.property.name === "Fragment";
}

function toJsx(p, type, props, key) {
  const attrs = [];
  let children = [];
  if (key) attrs.push(t.jsxAttribute(t.jsxIdentifier("key"), t.jsxExpressionContainer(key)));
  if (t.isObjectExpression(props)) {
    for (const prop of props.properties) {
      if (t.isSpreadElement(prop)) { attrs.push(t.jsxSpreadAttribute(prop.argument)); continue; }
      if (!t.isObjectProperty(prop) || prop.computed) { attrs.push(t.jsxSpreadAttribute(t.objectExpression([prop]))); continue; }
      const name = t.isIdentifier(prop.key) ? prop.key.name : t.isStringLiteral(prop.key) ? prop.key.value : null;
      if (name === "children") { children = childList(prop.value); continue; }
      if (!name || !/^[A-Za-z_][\w-]*(:[\w-]+)?$/.test(name) || name.includes(":")) { attrs.push(t.jsxSpreadAttribute(t.objectExpression([prop]))); continue; }
      attrs.push(t.jsxAttribute(t.jsxIdentifier(name), attrValue(prop.value)));
    }
  } else if (props && !t.isNullLiteral(props)) {
    attrs.push(t.jsxSpreadAttribute(props));
  }
  if (isFragment(type) && !key) {
    if (attrs.length) warnings.push("fragment with props");
    return t.jsxFragment(t.jsxOpeningFragment(), t.jsxClosingFragment(), children);
  }
  let name;
  if (isFragment(type)) {
    name = t.jsxIdentifier(addImport("react", "named", "Fragment", null, p.scope));
  } else if (t.isStringLiteral(type)) {
    name = t.jsxIdentifier(type.value);
  } else if (t.isIdentifier(type)) {
    let n = type.name;
    if (!/^[A-Z]/.test(n)) {
      // lowercase identifiers are tags in JSX syntax: give the variable a capitalised name
      const binding = p.scope.getBinding(n);
      const next = uniqueName(p.scope, p.scope.hasBinding("Comp") ? "Comp" + n[0].toUpperCase() + n.slice(1) : "Comp");
      if (binding) binding.scope.rename(n, next); else warnings.push(`lowercase component ${n} without binding`);
      n = next;
    }
    name = t.jsxIdentifier(n);
  } else if (t.isMemberExpression(type) && !type.computed) {
    name = memberToJsx(type);
  } else {
    // dynamic type expression: hoist into a variable is not possible here; keep a createElement-like form
    warnings.push(`dynamic element type ${generate(type).code}`);
    name = t.jsxIdentifier("UnknownType");
  }
  const selfClosing = children.length === 0;
  return t.jsxElement(t.jsxOpeningElement(name, attrs, selfClosing), selfClosing ? null : t.jsxClosingElement(name), children, selfClosing);
}

function memberToJsx(node) {
  const object = t.isIdentifier(node.object) ? t.jsxIdentifier(node.object.name) : memberToJsx(node.object);
  return t.jsxMemberExpression(object, t.jsxIdentifier(node.property.name));
}

function childList(value) {
  const items = t.isArrayExpression(value) ? value.elements : [value];
  return items.map(child => {
    if (t.isJSXElement(child) || t.isJSXFragment(child)) return child;
    if (t.isStringLiteral(child) && /^[^{}<>\s&](?:[^{}<>&\n]*[^{}<>\s&])?$/.test(child.value) && !/\s\s/.test(child.value)) return t.jsxText(child.value);
    return t.jsxExpressionContainer(child);
  });
}

function attrValue(value) {
  if (t.isStringLiteral(value) && !/["\\\n\r\t]/.test(value.value) && !/[{}<>]/.test(value.value) && value.value !== "") return t.stringLiteral(value.value);
  if (t.isBooleanLiteral(value, { value: true })) return null;
  return t.jsxExpressionContainer(value);
}

function isRequire(node) {
  return t.isCallExpression(node) && t.isIdentifier(node.callee, { name: "require" }) && t.isStringLiteral(node.arguments[0]);
}
function requireId(node) {
  return node.arguments[0].value.replace(/^\.\//, "").replace(/\.js$/, "");
}

// 4. Emit imports at the top, sorted like a hand-written file: packages first, then "@/…".
const importNodes = [...imports.entries()]
  .sort(([a], [b]) => (a.startsWith("@/") ? 1 : 0) - (b.startsWith("@/") ? 1 : 0) || a.localeCompare(b))
  .map(([from, entry]) => {
    const specifiers = [];
    if (entry.default) specifiers.push(t.importDefaultSpecifier(t.identifier(entry.default)));
    if (entry.namespace) return t.importDeclaration([t.importNamespaceSpecifier(t.identifier(entry.namespace)), ...(entry.default ? [] : [])], t.stringLiteral(from));
    for (const [real, local] of entry.named)
      specifiers.push(t.importSpecifier(t.identifier(local), t.identifier(real)));
    return t.importDeclaration(specifiers, t.stringLiteral(from));
  });
// a namespace import cannot be combined with named ones in one declaration; emit named separately
for (const [from, entry] of imports) {
  if (entry.namespace && (entry.named.size || entry.default)) {
    const specifiers = [];
    if (entry.default) specifiers.push(t.importDefaultSpecifier(t.identifier(entry.default)));
    for (const [real, local] of entry.named) specifiers.push(t.importSpecifier(t.identifier(local), t.identifier(real)));
    importNodes.push(t.importDeclaration(specifiers, t.stringLiteral(from)));
  }
}
const header = self.directive ? [t.expressionStatement(t.stringLiteral(self.directive))] : [];
ast.program.body.unshift(...header, ...importNodes);

const output = generate(ast, { retainLines: false, jsescOption: { minimal: true } }).code;
(async () => {
  const prettier = require("prettier");
  let formatted = output;
  try {
    formatted = await prettier.format(output, {
      parser: "babel-ts", printWidth: 120, semi: true, singleQuote: false, trailingComma: "none", arrowParens: "avoid"
    });
  } catch (error) {
    warnings.push("prettier failed: " + error.message.split("\n")[0]);
  }
  fs.mkdirSync(path.dirname(outFile), { recursive: true });
  fs.writeFileSync(outFile, formatted);
  if (warnings.length) console.error(`[${moduleId}] ` + [...new Set(warnings)].join(`\n[${moduleId}] `));
})();
