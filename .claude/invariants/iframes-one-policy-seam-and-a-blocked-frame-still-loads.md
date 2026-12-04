# Iframes: layout and script read one policy, and a blocked frame still fires `load`

**Rule 1.** Whether a frame may be shown is decided by the engine's policy objects (`FrameEmbedding`, `ContentSecurityPolicyList`, `CrossOriginPolicy`, `Sandboxing`), called from both the layout path (`HtmlDocument.Frames.cs`) and the script path (`ScriptHostServices.MayEmbed`/`MayFrame`, `ScriptRuntime.Attributes.cs`). A rule added to one path only means a PDF render and a scripted page disagree about the same frame. Add the rule to the shared class and call it from both.

**Rule 2.** A frame that is blocked (header, policy, sandbox, isolation) is still a frame: it keeps its box, is listed in `HtmlDocument.Frames` with the source `blocked`, shows blank, and its element still gets `load`; a script sees a window of no origin. Code that treats "blocked" as "not there" shifts layout and breaks pages that wait for `load`.

**Symptom if broken:** an XFO/COEP test passes in the scripted path and the PDF path renders the page anyway (or the reverse); a page waiting on an iframe `load` never continues.
