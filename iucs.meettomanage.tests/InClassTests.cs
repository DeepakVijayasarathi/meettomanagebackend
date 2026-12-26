using System.Collections.Concurrent;
using System.Reflection;
using iucs.meettomanage.api.Hubs;
using Xunit;

namespace iucs.meettomanage.tests
{
    public class InClassTests
    {
        [Fact]
        public void Lists_each_person_once_teacher_first_then_by_arrival_without_the_caller()
        {
            var session = Guid.NewGuid();
            var rooms = (ConcurrentDictionary<string, ConcurrentDictionary<string, ClassroomHub.ParticipantState>>)
                typeof(ClassroomHub).GetField("Rooms", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var me = Guid.NewGuid();
            var twoTabs = Guid.NewGuid();
            var start = DateTime.UtcNow;
            var room = rooms.GetOrAdd(session.ToString(), _ => new());
            room["a"] = new("Asha", "student", false, twoTabs, start);
            room["b"] = new("Asha", "student", false, twoTabs, start.AddSeconds(30));
            room["c"] = new("Me", "student", false, me, start);
            room["d"] = new("Meera", "teacher", false, Guid.NewGuid(), start.AddSeconds(60));
            room["e"] = new("Bala", "student", false, Guid.NewGuid(), start.AddSeconds(10));
            room["g"] = new("Admin", "teacher", false, Guid.NewGuid(), start.AddSeconds(5), IsStaff: true);
            room["f"] = new("Recording", "observer", false, Guid.NewGuid(), start);

            try
            {
                Assert.Equal(
                    [("Meera", "teacher"), ("Asha", "student"), ("Admin", "staff"), ("Bala", "student")],
                    ClassroomHub.PeopleIn(session, me));
                Assert.Empty(ClassroomHub.PeopleIn(Guid.NewGuid(), me));
            }
            finally
            {
                rooms.TryRemove(session.ToString(), out _);
            }
        }
    }
}
