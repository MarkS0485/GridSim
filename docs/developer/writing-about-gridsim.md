# Writing about GridSim

The mechanical rules (ASCII, EN-GB, tense, numbers) are in [STYLE.md](STYLE.md). This page is about posture: how GridSim
presents itself on the website, in the README and in the manual. The rule is **showcase first, honest once**.

## The rule

1. **Lead with what GridSim does today.** Every page opens with a capability, a real command, a real result and the
   payoff for the reader: speed, determinism (the same bits on every machine and run), breadth (power flow to EMT to
   protection to harmonics), offline and scriptable work, and the evidence trail.
2. **Say it once, in one place.** How the evidence was produced, what is and is not verified and where the limits are
   live on a single page: [How GridSim is verified](../validation/how-gridsim-is-verified.md) (on the website,
   `/validation`). Other pages link to it in a short line. They do not repeat it.
3. **Every claim is true.** Sell what exists. Never invent a feature, figure, customer, benchmark or validation. Use
   figures from the manual, the benchmarks and the release notes, with their source or the command that reproduces them.
4. **A limit that changes how to use a feature stays with the feature**, in a short `## Limits` section at the end of the
   chapter, stated plainly in one or two lines. A limit that is a general caveat about GridSim goes to the verification page.
5. **Verified, never validated.** GridSim's solvers and results are verified (against the mathematics, independent tools and
   published references). "Validated" is kept for what has not happened ("not validated against the real grid") and for the
   product's own tags and messages (`UnvalidatedAtScale`, "Nothing was validated"). Write "cross-checked" for a comparison
   with another tool.
6. **Product output is behaviour, not tone.** Evidence blocks, `UNSUPPORTED BUILD` stamps, provenance tags such as
   `INDICATIVE` and refusals are features. Describe what each means once, where it is owned, and leave the text alone.

## What to cut

- A disclaimer in a footer, a hero or an intro paragraph ("GridSim is unvalidated and makes no claim of ...").
- Stacked qualifiers on a capability line: "may", "should", "currently", "only", "merely", "experimental", "not yet".
- Apologetic framing: "founder-built", "a straightforward look", "stated plainly", "will not cross".
- Defence of the evidence on every page ("this does not prove ...").
- A page whose first screen tells the reader what GridSim will not do.

## What to keep

- Exact figures with units and the case they came from.
- The honest boundary, on the verification page, in full.
- Behaviour a user must know to use a feature correctly: a flag, a refusal, an exit code, a provenance tag.

## Do and do not

| Do not | Do |
|---|---|
| "GridSim is unvalidated and makes no claim of fitness for production, planning or operational use." (every page) | "Verified against independent tools. How GridSim is verified." (a link) |
| "Status: unvalidated, and stated plainly. Nothing in GridSim is validated, at any scale." (top of the README) | "One engine for the whole grid study, and the same answer on every machine." then the commands and the numbers |
| "The output is a trajectory of the model. It is never a statement about the real grid." | "The output is the full trajectory of your model, sample by sample, ready to plot or to check against another tool." |
| "Install the .NET SDK, build, run the tests, first solve." | "Download one archive and solve a power system in two minutes." |
| "GridSim targets bit-identical CPU results ... the documented exceptions define the boundary of that contract." | "The same inputs and build give bit-identical CPU results across supported operating systems, architectures and instruction-set tiers." (exceptions listed once on the validation page, linked) |
| "GridSim is an independent, founder-built engineering project." | "Ask a question about the grid and get the same answer on every machine." |
| "Containers ... wait for broader validation." | "Release downloads are the install route; container images are planned." |

## A page checklist

- Does the first screen say what the reader gets, with a real number or command?
- Is every figure on the page one you can trace to a run, a table or a release note?
- Are there per-page disclaimers? Replace each with a link to the verification page, or delete it.
- Is a limit that matters to this feature stated once, plainly, at the end?
- Does anything promise more than the code does today? Cut it.

## Reviewing a rewrite

Count the hedge words in running text (code stripped) before and after, run `python tools/docs/lint.py`, and read the page
as a new reader would. A showcase page that is also accurate needs no apology, and the honest page needs no sales
language: the two jobs are kept apart so each can be done well.
