/** The plugins' stylesheet is bundled as text (esbuild --loader:.css=text) and scoped in at mount. */
declare module '*.css' {
  const text: string;
  export default text;
}
