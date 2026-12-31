# AI assistant

The optional part of D-70 (FR-045): what it does, what is sent to an outside service, the settings, and the limits.

## 1. What it does

The administrator or the Dean chooses a timetable version and asks a question, for example "Which sections have no instructor?". The assistant explains the results of that version. It also knows the timetable itself, so it can answer who teaches what, when and where (D-73).

- **It only explains.** It can't change, create, approve or publish anything. The AI service gets text and returns text. It has no access to the system (NFR-009).
- **The figures come from our own evaluator**, the same one that judges the solvers. The AI model does not count anything. Below each answer, the page can show the facts it was based on, so the user can check it.
- **It is a chat that remembers the last messages (D-72).** The page sends up to three earlier questions with their answers along with a new question, so "What are their loads?" works.
- **The conversation is never saved.** It exists only on the open page. The server keeps no question, no answer and no history, not in the database and not in the log.
- **Only the administrator and the Dean** can use it (D-57). The Dean can ask only about versions the Dean may see (D-51).

## 2. The steps of one question

1. The server evaluates the chosen version, with the default weights, and writes the facts: violations of hard rules, soft penalties with weights, A1 to A6, sections without an instructor, and the load of each instructor. If the question is about the timetable, the lines that fit it are added (see below). What the question is about comes first, then what the earlier messages name. The facts are made new for every question, never taken from an earlier answer.
2. Every instructor name in the facts, in the earlier messages and in the question is replaced by a code, such as `Instructor 07`.
3. The complete text is checked once more. If a name or an e-mail address is still in it, **nothing is sent** and the user gets an error.
4. The text goes to the chosen model.
5. The codes in the answer are turned back into names on our server.

The codes are drawn again for every question. `Instructor 07` is another person next time. Therefore a code that stands in an earlier message is taken out. In doubt a number right after the word "instructor" counts as a code.

### The lines of the timetable (D-73)

A fact looks like this: `OS 3: Sunday and Wednesday 10:00–11:30, hall S-207, Instructor 07.`

- **Only lines that fit the question.** It must name an instructor, a course (short name or title), a section, a hall, a day or a time, or ask for online, unscheduled, 3-hour or other schools' sections. Everything it names must fit, for example "OS on Saturday". Otherwise no line is sent. The whole timetable is never sent unasked.
- **A follow-up** such as "When do they teach?" uses the newest earlier messages that name something. If the new question names something itself, only that decides which sections fit: "And on Monday?" lists everything on Monday. The earlier messages decide which come first, and the total line says how many belong to them.
- **Every list has exact totals**, for example "Timetable: 7 of 7 sections taught by Instructor 07 are shown". A list that is cut says so, and lists without room are counted. If nothing fits, the total is 0.
- **No conclusions from missing lines.** The model is told never to say that a hall, a time or an instructor is free. It should say that the facts don't contain it. The system has no list of free halls for it.
- An online section has no hall, and a section of another school has no instructor of ours. A 3-hour block and the separate Bootcamp session are named.
- The lines share the size limit with the results. The violations about the question keep at least a third of the room, and some room stays for the sections without an instructor and the loads.

### The earlier messages

Earlier answers hold real names, because the server put them back. So the server treats every earlier question and answer like a new question: names become the codes of this request, and e-mail addresses, account names and long numbers are taken out.

- The earlier messages come from the browser, so somebody could change them. The model is told that they are only context, may be wrong, and are not a source. They are sent as quoted text, never as the model's own words.
- If they are too long, the newest exchange stays (cut, if it is too long itself) and older ones are cut or left out. Names are replaced before the cut, so no half name can remain.
- If an earlier message has letters that can't be matched, for example Arabic ones, this exchange is left out. The new question is still answered.

## 3. What is sent and what is never sent

This matters only with an outside service. With `Off` and `Test`, nothing leaves the server.

| Sent | Never sent |
|---|---|
| Our fixed instructions to the model | Instructor names, aliases, or parts of them |
| The question and up to three earlier questions with answers, with codes instead of names | E-mail addresses and account names |
| Term, status, and how the version was made | The name of the version or the term (free text) |
| Rule numbers, counts, weights, penalties, A1 to A6 | Ranks |
| Course short names, section numbers, halls, student groups | Comments, such as form answers in free text or the Dean's comment |
| Loads with minimum and maximum, per code | Student data (the system has none) |
| Timetable lines that fit the question: section, days, clock times, hall or online, and the code of the instructor (D-73) | The whole timetable unasked; the size of a section, or unavailable times beyond what a violation says |
| Course titles, when the question names a course by its title | |
| Single points from the violations, per code, such as "answered 'No' to Saturday", "did not tick this course" or "is unavailable" | Numbers that identify a person, and long numbers typed in the question |

**A code is not full anonymity.** Somebody who knows the published timetable could work out who a code is from the courses. **With the timetable lines this is easier (D-73):** one known section, such as "OS 3 on Sunday at 10:00", is enough to connect the code with a person for that request, and then also the load and the violations in the same request. New codes for every request limit this to one request. The maximum load also hints at the rank, because the rank sets it. The owner accepts this for the demo with Groq, with **Zero Data Retention switched on** in the Groq account, and also the single preference points per code (D-71) and the timetable lines (D-73). Another service needs the owner's approval again.

### How names are found

- Full names and aliases, in upper or lower case, with extra spaces, hyphens or accents, or written as one word.
- A first or last name alone. If two to four people share it, the text says "Instructor 03 or Instructor 11". If more share it, it says only that the name is shared.
- Names with one typing mistake, from five letters on: one wrong, extra or missing letter ("Ahmed" for "Ahmad"), or two neighbouring letters swapped.
- **If a word is both a name and an ordinary word, the safe side wins.** In a question it counts as the name. In a fact, for example a course with the name of a person, the word is replaced by `[removed]`. The answer may then be less clear. The only exceptions are the words of our own fixed instructions, because these are the same for everybody. With the current data there is no such course.
- **Questions must be in English letters (D-71).** A name in Arabic letters can't be compared with the Latin names in the database, so such a question is refused with an explanation.

## 4. Settings

Section `Assistant` in `appsettings.json`, or environment variables such as `Assistant__Provider`.

| Setting | Meaning | Default |
|---|---|---|
| `Provider` | `Off`: switched off. `Test`: a fixed, labelled answer made from the facts, without an AI model and without network. `OpenAiCompatible`: an outside service | `Off` (`Test` on a developer's computer) |
| `BaseAddress` | Address of the service; must start with `https` (`http` only for a service on the same computer) | Groq |
| `Model` | Name of the model | `openai/gpt-oss-120b` |
| `TimeoutSeconds` | Longest wait for an answer | 30 |
| `MaxAnswerTokens` | Longest answer (a token is about four letters) | 1500 |
| `MaxFactsCharacters` | Longest list of facts for one question | 9000 |
| `MaxHistoryCharacters` | Longest text of all earlier messages together; 0 = they are not used | 3000 |
| `ApiKey` | Secret key of the service. **Never in a file of the repository** | empty |

Nothing is sent until somebody sets `Provider` to `OpenAiCompatible` **and** gives a key. A typing mistake in `Provider` counts as `Off`.

Before using Groq, check that Zero Data Retention is on in the account (D-71). The program can't check this itself.

To switch on an outside service on your own computer, run these commands in `htu-timetabling-api/src/Timetabling.Api` and start the API again. The first one stores the key outside the repository:

```powershell
dotnet user-secrets set "Assistant:ApiKey" "<the key>"
```

```powershell
dotnet user-secrets set "Assistant:Provider" "OpenAiCompatible"
```

To go back to the test model:

```powershell
dotnet user-secrets remove "Assistant:Provider"
```

## 5. Errors

| Code | Meaning |
|---|---|
| 400 | The question is empty, longer than 500 characters, or not in English letters. Or the history has more than three exchanges, an empty part, a question over 500 or an answer over 20,000 characters |
| 404 | The version doesn't exist, or this role may not see it |
| 429 | The limit of the service is reached; wait a minute |
| 503 | Switched off, key missing, service down or too slow, or a name could not be removed |

The rest of the system keeps working in all these cases.

## 6. Limits

- **The answer can be wrong.** A language model can misread a fact. The facts are right; the sentence around them may not be. The facts decide.
- **English only for now (D-71).** Questions and answers are in English, also when the page is shown in Arabic.
- **It remembers only three exchanges.** The page starts a new chat for another version; the server does not check this. Figures always come from the chosen version.
- **A name that changes during a chat:** if an instructor is renamed or an alias is deleted while a chat is open, the old name in an earlier answer is no longer known and could be sent. Start a new chat after such a change.
- **It knows only the facts of one version.** It can't compare versions, say why a solver chose something, or find a free hall or a free time. It should say that the facts don't contain the answer.
- **Timetable questions need a name.** "When is OS section 3?" works; "When is section 3?" works only after a question about one course. Words such as "morning" are not understood as a time, but "before 11:30" is. A course whose short name is an ordinary word, such as Security or Planning, counts as named when the word is used.
- **Long lists are cut** to the size limit, and the facts say so. The totals are never cut.
- **Names we can't find:** a name with two or more typing mistakes, a short name (up to four letters) with one mistake, a nickname that isn't an alias, a name of somebody who is not in the instructor list (a student, for example), or a name disguised on purpose. Please don't write such names in a question.
- **Speed limit of the free plan:** one question needs about 3,000 to 6,000 tokens, with earlier messages more than without (an estimate), and the free plan allows about 8,000 per minute. That is one or two questions per minute.
- **No real service was tried yet.** The outside connection was tested with a stand-in that checks the exact text sent. Whether Groq accepts the request and how good its answers are is still open.

## 7. Where it is in the code

`htu-timetabling-api/src/Timetabling.Api/Assistant/`:

| File | Task |
|---|---|
| `AssistantService.cs` | The steps of section 2 |
| `AssistantFacts.cs` | Writes the facts |
| `AssistantTimetable.cs` | Finds what a question names and writes the timetable lines that fit |
| `InstructorNames.cs` | Names to codes and back, and the last check |
| `AssistantHistory.cs` | Which earlier messages are used, and how they are cut |
| `AssistantPrompt.cs` | The fixed instructions and the complete text |
| `AssistantProviders.cs` | The test model and the outside service |
| `AssistantOptions.cs` | The settings |

The tests are in `tests/Timetabling.Api.Tests/Assistant/`.
