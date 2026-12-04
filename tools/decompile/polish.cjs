// Behaviour-preserving style pass over generated source files:
//   - `let` declarations that are never reassigned become `const`
//   - `import * as React` is dropped when React is not referenced
// Usage: node polish.cjs <file...>
const fs = require("fs");
const parser = require("@babel/parser");
const traverse = require("@babel/traverse").default;
const generate = require("@babel/generator").default;
const t = require("@babel/types");
const prettier = require("prettier");

(async () => {
  for (const file of process.argv.slice(2)) {
    const code = fs.readFileSync(file, "utf8");
    const ast = parser.parse(code, { sourceType: "module", plugins: ["jsx", "typescript"] });
    // `var a; … f((a = x)); …` / `var a; a = x;`  ->  `const a = x; f(a);` (inlined helper calls left by the minifier)
    traverse(ast, {
      VariableDeclaration(p) {
        if (p.node.kind !== "var" || p.node.declarations.length !== 1 || p.node.declarations[0].init) return;
        const id = p.node.declarations[0].id;
        if (!t.isIdentifier(id)) return;
        const binding = p.scope.getBinding(id.name);
        if (!binding || binding.constantViolations.length !== 1) return;
        const assignment = binding.constantViolations[0];
        if (!assignment.isAssignmentExpression({ operator: "=" })) return;
        const statement = assignment.getStatementParent();
        if (!statement || statement.parentPath !== p.parentPath) return;
        const body = p.parentPath.get(p.listKey);
        const declIndex = body.indexOf(p), statementIndex = body.findIndex(s => s.node === statement.node);
        if (statementIndex <= declIndex) return;
        // every reference must come after the assignment statement
        if (binding.referencePaths.some(r => r.node.start < assignment.node.end)) return;
        if (statement.isExpressionStatement() && statement.node.expression === assignment.node) {
          statement.replaceWith(t.variableDeclaration("const", [t.variableDeclarator(id, assignment.node.right)]));
          p.remove();
          return;
        }
        // `if ((a = x) || …)` – the assignment is the first thing the condition evaluates
        if (statement.isIfStatement()) {
          let first = statement.node.test;
          while (t.isLogicalExpression(first) || t.isBinaryExpression(first)) first = first.left;
          if (first === assignment.node) {
            statement.insertBefore(t.variableDeclaration("const", [t.variableDeclarator(t.identifier(id.name), assignment.node.right)]));
            assignment.replaceWith(t.identifier(id.name));
            p.remove();
            return;
          }
        }
        const call = assignment.parentPath;
        const safeCallee = callee => t.isIdentifier(callee) || (t.isMemberExpression(callee) && !callee.computed && t.isIdentifier(callee.object));
        if (call.isCallExpression() && call.node.arguments[0] === assignment.node && safeCallee(call.node.callee) &&
            statement.isExpressionStatement() && statement.node.expression === call.node) {
          statement.insertBefore(t.variableDeclaration("const", [t.variableDeclarator(t.identifier(id.name), assignment.node.right)]));
          assignment.replaceWith(t.identifier(id.name));
          p.remove();
        }
      }
    });
    // bare string statements left over from the obfuscator's string splitting: `("PARTY-ADJU");`
    traverse(ast, {
      ExpressionStatement(p) {
        if (t.isStringLiteral(p.node.expression) && !p.node.directive && p.parentPath.isProgram()) p.remove();
      }
    });
    traverse(ast, { Program(p) { p.scope.crawl(); } });
    traverse(ast, {
      VariableDeclaration(p) {
        if (p.node.kind !== "let") return;
        if (p.parentPath.isForXStatement() || p.parentPath.isForStatement()) return;
        if (p.node.declarations.some(d => !d.init)) return;
        const names = Object.keys(t.getBindingIdentifiers(p.node));
        const constant = names.every(name => {
          const binding = p.scope.getBinding(name);
          return binding && binding.constantViolations.length === 0;
        });
        if (constant) p.node.kind = "const";
      }
    });
    // `import * as zPrimitive from "zod"` -> `z` once no other binding uses that name
    traverse(ast, {
      Program(p) {
        p.scope.crawl();
        const used = new Set();
        p.traverse({ Scope(s) { for (const name of Object.keys(s.scope.bindings)) used.add(name); } });
        for (const name of Object.keys(p.scope.bindings)) used.add(name);
        for (const stmt of p.get("body")) {
          if (!stmt.isImportDeclaration()) continue;
          for (const spec of stmt.node.specifiers) {
            if (!t.isImportNamespaceSpecifier(spec) || !spec.local.name.endsWith("Primitive")) continue;
            const base = spec.local.name.slice(0, -"Primitive".length);
            if (base && !used.has(base) && /^[a-z]/.test(base)) p.scope.rename(spec.local.name, base);
          }
        }
      }
    });
    traverse(ast, {
      Program(p) {
        p.scope.crawl();
        for (const stmt of p.get("body")) {
          if (!stmt.isImportDeclaration() || stmt.node.source.value !== "react") continue;
          const ns = stmt.node.specifiers.find(s => t.isImportNamespaceSpecifier(s));
          if (ns && !p.scope.getBinding(ns.local.name)?.referenced) {
            let usedInTypes = false;
            p.traverse({ TSQualifiedName(q) { if (t.isIdentifier(q.node.left, { name: ns.local.name })) usedInTypes = true; } });
            if (!usedInTypes) stmt.remove();
          }
        }
      }
    });
    const output = generate(ast, { jsescOption: { minimal: true } }).code;
    const formatted = await prettier.format(output, {
      parser: "babel-ts", printWidth: 120, trailingComma: "none", arrowParens: "avoid"
    });
    fs.writeFileSync(file, formatted);
  }
})();
