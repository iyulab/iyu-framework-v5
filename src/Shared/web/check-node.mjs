// Exit 0 when the Node.js running this is one a screen's build supports (22.12, the lower bound of each screen's `engines.node`), else 3.
// A package's C# build runs it to tell "Node is here" from "Node is absent or too old" before it tries to build the screen. Written to run on
// any Node, old ones included: it reads the version, nothing else.
const [major, minor] = process.versions.node.split('.').map(Number);
const ok = major > 22 || (major === 22 && minor >= 12);
console.log(`node ${process.versions.node}${ok ? '' : ' - building a screen needs 22.12 or later'}`);
process.exit(ok ? 0 : 3);
