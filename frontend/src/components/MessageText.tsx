// Same ASCII username and punctuation boundaries as the server mention parser.
const mention = /(^|[\s([{,;:!?])(@[A-Za-z0-9_]{3,32})(?=$|[\s)\]},;:!?.])/g

export function MessageText({ content }: { content: string }) {
  const parts = []
  let position = 0
  for (const match of content.matchAll(mention)) {
    const start = match.index + match[1].length
    parts.push(content.slice(position, start))
    parts.push(<mark className="mention" key={start}>{match[2]}</mark>)
    position = start + match[2].length
  }
  parts.push(content.slice(position))
  return <>{parts}</>
}
