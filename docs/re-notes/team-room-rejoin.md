# Team room after a battle (client 2.11.0 RVAs)

## Server behavior
- `/battle/result` from a current member reopens the team: members cleared, not started, no host.
- The first member back (`/battle/teamRejoin` or `teamJoin`) becomes host. `/battle/teamUpdate` from a member
  overrides that. Only the host's `/battle/teamEntry` is accepted.

## Client facts
- `SendTeamEntry` (0x13E80CC, "Set Team") is gated on the Photon master (`IsMyPlayerMaster`, 0x18D6C84).
- `SendTeamUpdate` (0x13E8D1C) comes from `UpdateTeam` (0x13F12C4) on player enter/leave, gated on the stored
  `_masterUserId` (join-team-room state +0x18) matching the local user. The source of that value is unresolved.
- A `/battle/teamJoin` status error shows "Matching Error / Room End" (`CallbackTeamJoinFailed`, 0x13E77FC).
  Only non-master clients send `teamJoin`.
- A `/battle/teamEntry` status error sets the `RoomNetworkError` room property (0x13E8434), so every client in
  the room shows the network error window. Seen live as "Title Network Error" on both clients.
- The master leaving a waiting room closes it and dissolves the team (`CallbackMasterClientSwitched`, 0x13F101C).

## Known gap
The server gets no signal when a member leaves a waiting room. If the first member back leaves before anyone else
returns, the server still treats them as host, and a later lone room master has `teamEntry` rejected until a
`teamUpdate` from them arrives. Not reproduced live.
