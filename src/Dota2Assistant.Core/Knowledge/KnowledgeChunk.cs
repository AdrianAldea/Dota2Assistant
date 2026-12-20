namespace Dota2Assistant.Core.Knowledge;

/// <summary>
/// One short note in the knowledge index: the unit that RAG finds and puts into a prompt.
/// Small notes about one thing ("Axe's lanes") are found more precisely than long pages about many things.
/// </summary>
/// <param name="Id">Stable id, e.g. "stratz:LEGEND_ANCIENT:2:vs", so a rebuild replaces the same note.</param>
/// <param name="Source">Where it came from ("stratz"). A rebuild of one source replaces only that source's notes.</param>
/// <param name="HeroId">The hero the note is about, or null. Used to filter before the vector search.</param>
/// <param name="Title">Short title shown in search results.</param>
/// <param name="Text">The text the model reads, and the text that was embedded.</param>
public sealed record KnowledgeChunk(string Id, string Source, int? HeroId, string Title, string Text);

/// <summary>A note found by a search, with its similarity to the question (cosine, -1 to 1; higher is closer).</summary>
public sealed record KnowledgeHit(KnowledgeChunk Chunk, double Score);
