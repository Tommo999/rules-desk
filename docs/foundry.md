# Connect Rules Desk to Foundry

Use the Foundry V14 module with the Windows desktop app on the GM's PC. Players only need the Foundry module enabled in the world. They can open **Rules Desk** from the Token controls or press **Alt+R**.

## Install the module

- For the disposable Docker test instance, copy the module folder into `/data/Data/modules/rules-desk` and restart Foundry so Setup discovers it. Join the test world as GM, open **Manage Modules**, and enable **Rules Desk**.
- In Foundry Setup, open **Add-on Modules → Install Module** and paste the stable manifest URL into the **Manifest URL** field. After installation, use **Update** in Foundry Setup for new module releases. For a hosted server that requires ZIP uploads, use the versioned ZIP from the [Foundry releases](https://github.com/Tommo999/rules-desk/releases).

  ```text
  https://raw.githubusercontent.com/Tommo999/rules-desk/foundry-manifest/module.json
  ```

## Pair the desktop and GM window

1. Launch Rules Desk with the .NET 10 Desktop Runtime and ASP.NET Core Runtime installed. Click **Foundry Connection** and enter the address of the Foundry tab. The disposable Docker default is `http://127.0.0.1:18000`. For hosted worlds, enter their actual HTTPS address.
2. Select **Start pairing**. In the Foundry GM window, enter the code and select **Connect**. Use Chrome or Edge on the same PC as Rules Desk and allow loopback access if prompted.
3. Live suggestions arrive in the private queue. **Send to Foundry** adds a Live or Search card manually. Choose **Post to chat**, **Share to panel**, or **Share to both** on the GM card.
4. **Auto-share to panel** starts off. Turning it on shares new live suggestions to the player panel. It resets on disconnect and leaves older and manually sent cards in the private queue.
5. If local access is blocked, use **Copy Foundry card** on the desktop and **Paste card** in Foundry. The pasted reference stays private until you share it.

The bridge listens on `127.0.0.1:42719`. It sends only the card ID, title, source, summary, and HTTPS link. The private queue lives in the GM tab. Shared chat messages live in world chat, and shared panel cards live in a read-only journal for players. Cards never open a player's window automatically.

If pairing fails, confirm the Foundry hostname and port match the desktop address exactly. After five minutes, generate a fresh code. On a loading or disconnected tab, reconnect from the GM window. Never use a campaign world to run the disposable test.
