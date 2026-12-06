using System;
using System.Collections.Generic;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Steam.Integration.Callbacks;
using SteamKit2;
using SteamKit2.Internal;

namespace ASFNotify.Steam;

// Reads the per-type pending counts (gifts, account alerts, ...) straight from Steam's
// ClientUserNotifications message. Up to ASF V6 the plugin got them from ASF's UserNotificationsCallback
// via reflection; V7 made that callback internal. SteamClient hands every packet to every registered
// handler, so this runs next to ASF's own ArchiHandler without taking anything away from it.
// Parsing mirrors ArchiHandler on purpose: the trimmed ASF container only keeps what ASF itself uses.
internal sealed class UserNotificationsHandler : ClientMsgHandler {
	private readonly Action<IReadOnlyDictionary<EUserNotification, uint>> OnCounts;

	internal UserNotificationsHandler(Action<IReadOnlyDictionary<EUserNotification, uint>> onCounts) {
		ArgumentNullException.ThrowIfNull(onCounts);

		OnCounts = onCounts;
	}

	public override void HandleMsg(IPacketMsg packetMsg) {
		ArgumentNullException.ThrowIfNull(packetMsg);

		if (packetMsg.MsgType != EMsg.ClientUserNotifications) {
			return;
		}

		// An exception here would surface on SteamKit's network thread, so nothing may escape.
		try {
			ClientMsgProtobuf<CMsgClientUserNotifications> message = new(packetMsg, SteamKitProtobuf.Model);

			// Only the types Steam actually sent; an absent type means "no news", not zero.
			Dictionary<EUserNotification, uint> counts = [];

			if (message.Body.notifications != null) {
				foreach (CMsgClientUserNotifications.Notification notification in message.Body.notifications) {
					counts[(EUserNotification) notification.user_notification_type] = notification.count;
				}
			}

			OnCounts(counts);
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericWarningException(e);
		}
	}
}
